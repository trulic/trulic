using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Mutation;

internal static class MutationVariantGenerator
{
    public static IReadOnlyList<MutationVariant> Generate(ModuleDecl module) =>
        Generate(module, new[] { module });

    /// <summary>The variants of the one module of <paramref name="source"/>, written as edits of its text.</summary>
    public static IReadOnlyList<MutationVariant> Generate(SourceModule source) =>
        Generate(source.Module, new[] { source.Module }, source);

    /// <summary>The variants of <paramref name="module"/>. With <paramref name="source"/>, the text the module was
    /// parsed from, each variant is an edit of that text (<see cref="MutationTextEdit"/>) and parses its module when
    /// read. Without it, each variant names its mutation and has no module (<see cref="MutationVariant.Unwritten"/>),
    /// for a reader that needs only the identities, such as the editor placing a survivor.</summary>
    public static IReadOnlyList<MutationVariant> Generate(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, SourceModule? source = null)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        var moduleLookup = ModuleVisibility.BuildModuleLookup(allModules);
        var ctx = new Context(
            module,
            allModules,
            ModuleAnalysis.Build(module, allModules),
            VariantDomains.BuildIndex(module, allModules, moduleLookup),
            BoundNames.OfModule(module, allModules),
            VisibleFunctionNames(module, allModules))
        {
            Source = source is null ? null : Written(module, source),
        };

        foreach (var declaration in module.Declarations)
        {
            ctx.Declaration = declaration;
            ctx.SubjectKind = SubjectKindOf(declaration);
            ctx.LocalNames = LocalNamesOf(ctx.Analysis, declaration);
            var inherited = InheritedRoots(declaration);
            ctx.Copies = ClauseCopies(declaration);
            foreach (var root in CodeRootEnumerator.Enumerate(module, declaration, allModules))
            {
                if (inherited.Contains(root.Node)) continue;
                ctx.Part = MutationEditedPart.Of(declaration, root.Node);
                IReadOnlyList<BinaryExpr> checkOperandDropSites = [];
                if (root.Kind == CodeRootKind.CheckCondition)
                {
                    AddSoleCheckDrop(ctx, root.Node, root.TargetFqn);
                    checkOperandDropSites = CheckOperandDropSites(root.Node);
                }
                if (root.Kind == CodeRootKind.RejectionPayload
                    && !DefinesAliasRejection(declaration, root.Node))
                    AddRejectionSwaps(ctx, root.Node, root.Scope, root.TargetFqn);

                var sites = WrittenSites(
                    HirReader.After.CollectMemberOperations(root, ctx.Analysis, node => IsCandidate(ctx, node)), root.Node);
                if (sites.Count == 0)
                {
                    AddCheckOperandDrops(ctx, checkOperandDropSites, root.TargetFqn);
                    continue;
                }

                ctx.Claimed = ClaimedValues(sites, root);
                foreach (var site in sites)
                {
                    AddSiteVariants(ctx, site, root);
                    if (site.Node is BinaryExpr binary
                        && checkOperandDropSites.Any(candidate => ReferenceEquals(candidate, binary)))
                        AddCheckOperandDrops(ctx, binary, root.TargetFqn);
                }
            }
            if (declaration is FunctionDecl function)
            {
                ctx.Part = function.Body is null ? null : new MutationEditedPart.Body();
                AddParameterTranspositions(ctx, function);
            }
            ctx.Part = null;
            AddArrowEdits(ctx, declaration);
        }

        return ctx.Results;
    }

    // The text of `module`. A text parsed apart from the module shares no node with it, so no site would find its
    // text and every variant would be lost; that is the caller's mistake, and it fails here.
    private static MutationSource Written(ModuleDecl module, SourceModule source)
    {
        var written = new MutationSource(source);
        return written.Holds(module)
            ? written
            : throw new ArgumentException(
                $"The text given for module '{module.Name}' is not the parse the module came from.", nameof(source));
    }

    // The parameters of a function and the names its body binds: the names that read as a value in the place of a
    // receiver. Elsewhere no name is known to, so a name moved there goes in parentheses.
    private static HashSet<string> LocalNamesOf(ModuleAnalysis analysis, AstNode declaration)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (declaration is not FunctionDecl function)
            return names;
        foreach (var parameter in function.Params)
            names.Add(parameter.Name);
        if (function.Body is { } body)
            names.UnionWith(HirReader.After.BindersUnder(body, new Dictionary<string, string>(StringComparer.Ordinal), analysis));
        return names;
    }

    private static bool PlainName(Context ctx, AstNode node) =>
        node is IdentifierExpr { Name: var name } && ctx.LocalNames.Contains(name);

    private static HashSet<AstNode> InheritedRoots(AstNode declaration)
    {
        var roots = new HashSet<AstNode>(ByReference.Instance);
        var block = declaration switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            _ => null,
        };
        foreach (var entry in block?.Entries ?? [])
        {
            foreach (var arrow in entry.Arrows.Where(arrow => arrow.Inherited))
            {
                if (arrow.TargetVariant is { } target) roots.Add(target);
                if (!arrow.ClauseCopy) continue;
                foreach (var check in arrow.Checks)
                {
                    roots.Add(check.Condition);
                    roots.Add(check.RejectsExpr);
                }
                foreach (var update in arrow.WithUpdates)
                    roots.Add(update.Value);
            }
        }
        return roots;
    }

    private static Dictionary<AstNode, List<AstNode>> ClauseCopies(AstNode declaration)
    {
        var copies = new Dictionary<AstNode, List<AstNode>>(ByReference.Instance);
        var block = declaration switch
        {
            ShapeDecl shape => shape.Transitions,
            EntityDecl entity => entity.Transitions,
            _ => null,
        };
        var written = new Dictionary<string, TransitionArrow>(System.StringComparer.Ordinal);
        foreach (var entry in block?.Entries ?? [])
        {
            foreach (var other in entry.Arrows.Where(arrow => arrow.Inherited))
            {
                if (!other.ClauseCopy)
                {
                    written[entry.Name] = other;
                    continue;
                }
                if (!written.TryGetValue(entry.Name, out var first)) continue;
                var own = first.Checks.Zip(other.Checks, (check, copy) => (check, copy));
                foreach (var (check, copy) in own)
                {
                    Pair(check.Condition, copy.Condition);
                    Pair(check.RejectsExpr, copy.RejectsExpr);
                }
                foreach (var (update, copy) in first.WithUpdates.Zip(other.WithUpdates, (update, copy) => (update, copy)))
                    Pair(update.Value, copy.Value);
            }
        }
        return copies;

        void Pair(AstNode node, AstNode copy)
        {
            foreach (var (original, counterpart) in AstClone.Correspondence(node, copy))
            {
                if (!copies.TryGetValue(original, out var list))
                    copies[original] = list = [];
                list.Add(counterpart);
            }
        }
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(AstNode obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static IReadOnlyList<BoundSite> WrittenSites(IReadOnlyList<BoundSite> sites, AstNode root)
    {
        if (sites.Count == 0 || ReferenceEquals(sites[0].Root, root)) return sites;
        var written = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        var selfReads = new HashSet<AstNode>(ByReference.Instance);
        foreach (var (node, rebuilt) in AstClone.Correspondence(root, sites[0].Root))
        {
            if (node.GetType() == rebuilt.GetType())
                written[rebuilt] = node;
            else if (node is MemberAccessExpr { Object: IdentifierExpr { Name: "self" } })
                selfReads.Add(rebuilt);
        }
        System.Diagnostics.Debug.Assert(
            sites.All(site => written.ContainsKey(site.Node) || selfReads.Contains(site.Node)),
            "WrittenSites dropped a site that is not a `self` read.");
        return sites
            .Where(site => written.ContainsKey(site.Node))
            .Select(site => site with { Node = written[site.Node], Root = root })
            .ToList();
    }

    private static bool IsCandidate(Context ctx, AstNode node) =>
        node is BinaryExpr or UnaryExpr or RoundedExpr or TableExpr or MatchExpr
            or RejectStatement or Block or ConstructExpr or IfExpr or IfStatement { ElseBlock: not null }
            or LiteralExpr { Kind: LiteralKind.Boolean }
            or MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 }
            or CallExpr { Target: MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: >= 2 } or IdentifierExpr }
            || node is IdentifierExpr id && ctx.VariantNames.Contains(id.Name);

    private static HashSet<AstNode> ClaimedValues(IReadOnlyList<BoundSite> sites, CodeRoot root)
    {
        var claimed = new HashSet<AstNode>(ByReference.Instance);
        if (root.Kind is CodeRootKind.RejectionPayload or CodeRootKind.TransitionTarget) claimed.Add(root.Node);
        if (root.Kind is CodeRootKind.TransitionGuard or CodeRootKind.CheckCondition
            && root.Node is LiteralExpr { Kind: LiteralKind.Boolean })
            claimed.Add(root.Node);
        AddConditionLiterals(root.Node);
        foreach (var site in sites)
        {
            switch (site.Node)
            {
                case TableExpr table:
                    foreach (var row in table.Rows)
                    {
                        claimed.Add(row.Result);
                        foreach (var pattern in row.Patterns) AddSubtree(pattern);
                    }
                    break;
                case MatchExpr match:
                    foreach (var arm in match.Arms)
                        claimed.Add(arm.Body is ExprStatement wrapped ? wrapped.Expression : arm.Body);
                    break;
                case RejectStatement reject:
                    claimed.Add(reject.Error);
                    break;
                case CallExpr call:
                    claimed.Add(call.Target);
                    break;
                case BinaryExpr binary:
                    if (binary.Left is LiteralExpr { Kind: LiteralKind.Boolean }) claimed.Add(binary.Left);
                    if (binary.Right is LiteralExpr { Kind: LiteralKind.Boolean }) claimed.Add(binary.Right);
                    break;
                case UnaryExpr { Operand: LiteralExpr { Kind: LiteralKind.Boolean } } unary:
                    claimed.Add(unary.Operand);
                    break;
            }
        }
        return claimed;

        void AddConditionLiterals(AstNode node)
        {
            switch (node)
            {
                case IfStatement { Condition: LiteralExpr { Kind: LiteralKind.Boolean } statementCondition }:
                    claimed.Add(statementCondition);
                    break;
                case IfExpr { Condition: LiteralExpr { Kind: LiteralKind.Boolean } expressionCondition }:
                    claimed.Add(expressionCondition);
                    break;
                case MatchExpr match:
                    foreach (var arm in match.Arms)
                        if (arm.Guard is LiteralExpr { Kind: LiteralKind.Boolean } guard)
                            claimed.Add(guard);
                    break;
            }
            foreach (var child in AstWalk.Children(node)) AddConditionLiterals(child);
        }

        void AddSubtree(AstNode node)
        {
            claimed.Add(node);
            foreach (var child in AstWalk.Children(node)) AddSubtree(child);
        }
    }

    private static void AddSiteVariants(Context ctx, BoundSite site, CodeRoot root)
    {
        switch (site.Node)
        {
            case BinaryExpr bin:
                AddBinaryOperatorSwap(ctx, bin, site.Scope, root.TargetFqn);
                break;
            case UnaryExpr una:
                // A negative numeric literal is a literal, and no literal is edited.
                if (MutationOperatorSeam.IsNegation(una.Operator)
                    || una.Operator == "-" && una.Operand is not LiteralExpr)
                {
                    Emit(ctx, una, una.Operand, MutationOp.NegationRemoval, root.TargetFqn,
                        TrulicExpressionFormatter.Format(una),
                        TrulicExpressionFormatter.Format(una.Operand),
                        edit: source => source.ReplaceWith(una, una.Operand));
                }
                break;
            case RoundedExpr rounded:
                if (MutationOperatorSeam.Rewrite(MutationOp.RoundingModeFlip, rounded.RoundingMode)
                    is { } flippedMode)
                {
                    Emit(ctx, rounded, rounded with { RoundingMode = flippedMode },
                        MutationOp.RoundingModeFlip, root.TargetFqn, rounded.RoundingMode, flippedMode,
                        edit: source => source.RoundingMode(rounded, flippedMode));
                }
                AddRoundingDigitSteps(ctx, rounded, root.TargetFqn);
                break;
            case TableExpr table:
                AddTableCellFlips(ctx, table, site.Scope, root.TargetFqn);
                break;
            case MatchExpr match:
                AddMatchArmResultSteps(ctx, match, site, root.TargetFqn);
                AddArmGuardDeletions(ctx, match, root.TargetFqn);
                break;
            case RejectStatement reject:
                AddRejectionSwaps(ctx, reject.Error, site.Scope, root.TargetFqn);
                break;
            case Block block:
                AddIfGuardDeletions(ctx, block, root.TargetFqn);
                break;
            case IfStatement branch:
                AddConditionNegation(ctx, branch.Condition, root.TargetFqn);
                break;
            case IfExpr branch:
                AddConditionNegation(ctx, branch.Condition, root.TargetFqn);
                break;
            case LiteralExpr literal:
                if (!ctx.Claimed.Contains(literal))
                    AddEnumerableValueStep(
                        ctx, literal, site.Scope, root.TargetFqn, MutationOp.VariantValueStep);
                break;
            case MemberAccessExpr or QualifiedIdentifierExpr or CallExpr or IdentifierExpr or ConstructExpr:
                if (site.Node is not (IdentifierExpr or ConstructExpr))
                    AddIntrinsicReplacement(ctx, site, root.TargetFqn);
                if (site.Node is CallExpr call)
                    AddArgumentTranspositions(ctx, call, root.TargetFqn);
                if (!ctx.Claimed.Contains(site.Node))
                    AddVariantStep(ctx, site.Node, site.Scope, root.TargetFqn, MutationOp.VariantValueStep);
                break;
        }
    }

    private static void AddIntrinsicReplacement(Context ctx, BoundSite site, string targetFqn)
    {
        var operation = IntrinsicOperations.Resolve(site, ctx.Analysis);
        if (operation is { CollectionContract: not null, ResolvedCollectionReceiver.Element: { } element }
            && IntrinsicCallSignatures.IsCollatedSort(operation.Member.MemberName, operation.Arguments.Count)
            && site.Node is CallExpr call
            && call.Arguments[0] is LambdaExpr selector
            && HirReader.After.CollectionLambdaResult(selector, element, site, ctx.Analysis) is { } selectorResult
            && ctx.Analysis.ResolveBaseType(selectorResult)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "String" }
            && call.Arguments[1] is IdentifierExpr { Name: "Collation" }
            && operation.ArgumentTypes[1] is { } capability
            && ctx.Analysis.ResolveBaseType(capability)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Collation" })
        {
            var target = TrulicExpressionFormatter.Format(call.Target);
            var selectorText = $"{selector.Parameter} => {TrulicExpressionFormatter.Format(selector.Body)}";
            Emit(
                ctx, call, call with { Arguments = [call.Arguments[0]] },
                MutationOp.CollationCapabilityElision, targetFqn,
                $"{target}({selectorText}, {TrulicExpressionFormatter.Format(call.Arguments[1])})",
                $"{target}({selectorText})",
                edit: source => source.Written(call.Arguments[0]) is { } kept && source.Written(call.Arguments[1]) is { } dropped
                    ? [new Syntax.Tree.TextChange(new Syntax.Tree.SourceSpan(kept.Span.End, dropped.Span.End - kept.Span.End), "")]
                    : null);
            return;
        }
        if (operation is not { IsAccepted: true, Signature: not null }) return;
        var member = operation.Member;
        var signature = operation.Signature;

        Func<MutationSource, IReadOnlyList<Syntax.Tree.TextChange>?>? edit = signature.MutationKind switch
        {
            IntrinsicMutationKind.ReplaceMember => source => source.Rename(site.Node, signature.MutationMember!),
            IntrinsicMutationKind.ReplaceWithReceiver => source => source.Written(member.Object) is { } receiver
                ? source.Replace(site.Node, WithValues(source, receiver, operation.AliasHops))
                : null,
            IntrinsicMutationKind.ReplaceWithHead => source => source.Rename(site.Node, "Head"),
            IntrinsicMutationKind.ReverseResult => source => source.Node(site.Node) is { } written
                ? source.Replace(site.Node, source.Postfix(written, member: true) + ".Reverse")
                : null,
            IntrinsicMutationKind.ReverseReceiver => source => source.Written(member.Object) is { } receiver
                ? [new Syntax.Tree.TextChange(receiver.Span, source.Postfix(receiver, member: true) + ".Reverse")]
                : null,
            IntrinsicMutationKind.ReplaceWithEquality
                when site.Node is CallExpr { Arguments: [var other] }
                     && operation.ArgumentTypes[0] is { } otherType
                     && ctx.Analysis.ResolveBaseType(otherType) is { } otherBase =>
                source => source.Written(member.Object) is { } left && source.Written(other) is { } right
                    ? source.Replace(site.Node,
                        $"({WithValues(source, left, operation.AliasHops, 3)} == {WithValues(source, right, otherBase.AliasHops, 3)})")
                    : null,
            _ => null,
        };
        AstNode? replacement = signature.MutationKind switch
        {
            IntrinsicMutationKind.ReplaceMember => RenameMember(site.Node, signature.MutationMember!),
            IntrinsicMutationKind.ReplaceWithReceiver =>
                UnwrapReceiver(member.Object, operation.AliasHops),
            IntrinsicMutationKind.ReplaceWithHead => RenameMember(site.Node, "Head"),
            IntrinsicMutationKind.ReverseResult =>
                new MemberAccessExpr(site.Node, "Reverse", site.Node.Location),
            IntrinsicMutationKind.ReverseReceiver
                when site.Node is CallExpr joined && !ListBuilders.AlwaysEmpty(member.Object) =>
                joined with
                {
                    Target = new MemberAccessExpr(
                        new MemberAccessExpr(member.Object, "Reverse", member.Object.Location),
                        member.MemberName, member.Location),
                },
            IntrinsicMutationKind.ReplaceWithEquality
                when site.Node is CallExpr { Arguments: [var other] }
                     && operation.ArgumentTypes[0] is { } otherType
                     && ctx.Analysis.ResolveBaseType(otherType) is { } otherBase =>
                new BinaryExpr(
                    UnwrapReceiver(member.Object, operation.AliasHops), "==",
                    UnwrapReceiver(other, otherBase.AliasHops), site.Node.Location),
            _ => null,
        };
        if (replacement is not null && edit is not null)
        {
            Emit(
                ctx,
                site.Node,
                replacement,
                MutationOp.IntrinsicCallReplacement,
                targetFqn,
                TrulicExpressionFormatter.Format(site.Node),
                TrulicExpressionFormatter.Format(replacement),
                edit: edit);
        }

        if (signature.Name is "mod" or "rem"
            && site.Node is CallExpr { Arguments: [var divisor] } remainderCall
            && !string.Equals(
                LogicHasher.NormalForm(member.Object), LogicHasher.NormalForm(divisor),
                StringComparison.Ordinal))
        {
            var transposed = remainderCall with
            {
                Target = new MemberAccessExpr(divisor, member.MemberName, member.Location),
                Arguments = [member.Object],
            };
            Emit(
                ctx,
                remainderCall,
                transposed,
                MutationOp.ArgumentTransposition,
                targetFqn,
                TrulicExpressionFormatter.Format(remainderCall),
                TrulicExpressionFormatter.Format(transposed),
                edit: source => source.Swap(member.Object, divisor, firstIsReceiver: true, plainName: PlainName(ctx, divisor)));
        }
    }

    private static AstNode? RenameMember(AstNode node, string replacement) => node switch
    {
        MemberAccessExpr member => member with { MemberName = replacement },
        QualifiedIdentifierExpr path => path with
        {
            Parts = [.. path.Parts.Take(path.Parts.Count - 1), replacement],
        },
        CallExpr call when RenameMember(call.Target, replacement) is { } target =>
            call with { Target = target },
        _ => null,
    };

    // The written receiver, read through `.Value` once for each alias it unwraps.
    private static string WithValues(MutationSource source, Syntax.Tree.SyntaxNode written, int aliasHops, int precedence = 0)
    {
        if (aliasHops == 0)
            return precedence == 0 ? source.Text(written) : source.Operand(written, precedence);
        var text = source.Postfix(written, member: true);
        for (var i = 0; i < aliasHops; i++)
            text += ".Value";
        return text;
    }

    private static AstNode UnwrapReceiver(AstNode receiver, int aliasHops)
    {
        for (var i = 0; i < aliasHops; i++)
            receiver = new MemberAccessExpr(receiver, "Value", receiver.Location);
        return receiver;
    }

    // ---- Operator swaps -------------------------------------------------------

    private static void AddSoleCheckDrop(Context ctx, AstNode condition, string targetFqn)
    {
        if (ContainsBooleanConnective(condition)
            || condition is LiteralExpr { Kind: LiteralKind.Boolean, RawValue: "true" })
            return;
        var original = TrulicExpressionFormatter.Format(condition);
        Emit(ctx, condition, new LiteralExpr(LiteralKind.Boolean, "true", condition.Location),
            MutationOp.CheckOperandDrop, targetFqn, original, "true", removedOperand: original,
            edit: source => source.Replace(condition, "true"));
    }

    private static bool ContainsBooleanConnective(AstNode node) =>
        node is BinaryExpr binary && ClassifyBinaryOperator(binary.Operator) == MutationOp.BooleanConnectiveSwap
        || AstWalk.Children(node).Any(ContainsBooleanConnective);

    private static List<BinaryExpr> CheckOperandDropSites(AstNode condition)
    {
        var sites = new List<BinaryExpr>();
        Walk(condition);
        return sites;

        void Walk(AstNode node)
        {
            if (node is BinaryExpr binary
                && ClassifyBinaryOperator(binary.Operator) == MutationOp.BooleanConnectiveSwap)
                sites.Add(binary);
            foreach (var child in AstWalk.Children(node))
                Walk(child);
        }
    }

    private static void AddCheckOperandDrops(
        Context ctx, IReadOnlyList<BinaryExpr> sites, string targetFqn)
    {
        foreach (var site in sites)
            AddCheckOperandDrops(ctx, site, targetFqn);
    }

    private static void AddCheckOperandDrops(Context ctx, BinaryExpr binary, string targetFqn)
    {
        if (ClassifyBinaryOperator(binary.Operator) != MutationOp.BooleanConnectiveSwap) return;
        var original = TrulicExpressionFormatter.Format(binary);
        var left = OperandText(binary.Left);
        var right = OperandText(binary.Right);
        Emit(ctx, binary, binary.Right, MutationOp.CheckOperandDrop, targetFqn,
            original, TrulicExpressionFormatter.Format(binary.Right), removedOperand: $"{left} {binary.Operator}",
            removedConnective: binary.Operator, edit: source => source.ReplaceWith(binary, binary.Right));
        Emit(ctx, binary, binary.Left, MutationOp.CheckOperandDrop, targetFqn,
            original, TrulicExpressionFormatter.Format(binary.Left), removedOperand: $"{binary.Operator} {right}",
            removedConnective: binary.Operator, edit: source => source.ReplaceWith(binary, binary.Left));
    }

    private static string OperandText(AstNode operand) => operand is BinaryExpr binary
        && ClassifyBinaryOperator(binary.Operator) == MutationOp.BooleanConnectiveSwap
        ? $"({TrulicExpressionFormatter.Format(operand)})"
        : TrulicExpressionFormatter.Format(operand);

    private static void AddBinaryOperatorSwap(
        Context ctx, BinaryExpr bin, IReadOnlyDictionary<string, string> scope, string targetFqn)
    {
        var op = ClassifyBinaryOperator(bin.Operator);
        if (op is null) return;

        if (MutationOperatorSeam.Rewrite(op.Value, bin.Operator) is not { } replacement) return;

        if (op == MutationOp.ArithmeticSwap)
        {
            var leftBase = HirReader.After.BaseTypeOf(bin.Left, scope, ctx.Analysis);
            var rightBase = HirReader.After.BaseTypeOf(bin.Right, scope, ctx.Analysis);
            if (!SwapKeepsTheType(bin.Operator, replacement, leftBase, rightBase))
            {
                if (MutationOperatorSeam.TypeKeepingFallback(op.Value, bin.Operator) is not { } fallback
                    || !SwapKeepsTheType(bin.Operator, fallback, leftBase, rightBase))
                    return;
                replacement = fallback;
            }
        }

        Emit(ctx, bin, bin with { Operator = replacement }, op.Value, targetFqn,
            bin.Operator, replacement, edit: source => source.BinaryOperator(bin, replacement));
    }

    private static MutationOp? ClassifyBinaryOperator(string op) => op switch
    {
        "<" or "<=" or ">" or ">=" or "==" or "!=" => MutationOp.RelationalSwap,
        "+" or "-" or "*" or "/" => MutationOp.ArithmeticSwap,
        "&&" or "||" => MutationOp.BooleanConnectiveSwap,
        _ => null,
    };

    private static bool SwapKeepsTheType(
        string op, string replacement, string? left, string? right)
    {
        var before = TemporalArithmetic.Classify(op, left, right);
        var after = TemporalArithmetic.Classify(replacement, left, right);
        if (before.IsTemporal || after.IsTemporal)
        {
            return before.Result is not null
                && string.Equals(before.Result, after.Result, StringComparison.Ordinal);
        }

        var original = HirReader.ClassifyScalarArithmetic(op, left, right).Result;
        return original is not null
            && original == HirReader.ClassifyScalarArithmetic(replacement, left, right).Result;
    }

    // ---- Decision-table cell flips --------------------------------------------

    private static void AddTableCellFlips(
        Context ctx, TableExpr table, IReadOnlyDictionary<string, string> scope, string targetFqn)
    {
        foreach (var row in table.Rows)
            AddEnumerableValueStep(ctx, row.Result, scope, targetFqn, MutationOp.TableCellFlip);
    }

    // ---- Match-arm result steps ------------------------------------------------

    private static void AddMatchArmResultSteps(
        Context ctx, MatchExpr match, BoundSite site, string targetFqn)
    {
        foreach (var branch in HirReader.After.BranchResults(
            match, site.Scope, site.Types, site.BoundTypes, ctx.Analysis))
        {
            var result = branch.Node is ExprStatement wrapped ? wrapped.Expression : branch.Node;
            AddEnumerableValueStep(
                ctx, result, branch.Scope, targetFqn, MutationOp.MatchArmResultStep);
        }
    }

    private static void AddEnumerableValueStep(
        Context ctx, AstNode value, IReadOnlyDictionary<string, string> scope,
        string targetFqn, MutationOp op)
    {
        if (value is not LiteralExpr { Kind: LiteralKind.Boolean } literal)
        {
            if (value is QualifiedIdentifierExpr or IdentifierExpr or CallExpr or ConstructExpr)
                AddVariantStep(ctx, value, scope, targetFqn, op);
            return;
        }
        var flipped = literal.RawValue == "true" ? "false" : "true";
        Emit(ctx, literal, literal with { RawValue = flipped }, op, targetFqn,
            literal.RawValue, flipped, edit: source => source.Replace(literal, flipped));
    }

    private static void AddVariantStep(
        Context ctx, AstNode cell, IReadOnlyDictionary<string, string> scope, string targetFqn,
        MutationOp op)
    {
        var reference = ResolveVariantReference(ctx, cell, scope);
        if (reference is not { } r) return;

        var order = new List<string>();
        foreach (var v in r.Domain.EffectiveVariants)
            if (r.DeclaredNames.Contains(v.Name) && PayloadSignaturesMatch(r.Payload, v.Fields, r.Shape))
                order.Add(v.Name);
        var index = order.IndexOf(r.VariantName);
        if (index < 0 || order.Count < 2) return;
        var next = order[(index + 1) % order.Count];

        var replacement = RenameVariant(cell, next);
        if (replacement is null) return;
        Emit(ctx, cell, replacement, op, targetFqn,
            TrulicExpressionFormatter.Format(cell), TrulicExpressionFormatter.Format(replacement),
            edit: source => source.Rename(cell, next));
    }

    // ---- Rounding precision steps ----------------------------------------------

    private static void AddRoundingDigitSteps(Context ctx, RoundedExpr rounded, string targetFqn)
    {
        if (rounded.Increment is null)
        {
            var places = rounded.DecimalPlaces;
            foreach (var step in new[] { (long)places - 1, (long)places + 1 })
            {
                if (step is < 0 or > int.MaxValue) continue;
                Emit(ctx, rounded, rounded with { DecimalPlaces = (int)step }, MutationOp.RoundingDigitStep,
                    targetFqn, $"to {places}", $"to {step}", edit: source => source.RoundingPlaces(rounded, step));
            }
            return;
        }

        if (rounded.Increment is not LiteralExpr literal) return;
        foreach (var up in new[] { false, true })
        {
            var stepped = IncrementLiteral(literal, up);
            Emit(ctx, rounded, rounded with { Increment = stepped }, MutationOp.RoundingDigitStep,
                targetFqn, $"by {literal.RawValue}", $"by {stepped.RawValue}",
                edit: source => source.Replace(literal, stepped.RawValue));
        }
    }

    private static LiteralExpr IncrementLiteral(LiteralExpr written, bool up)
    {
        var point = written.RawValue.IndexOf('.');
        if (point < 0) point = written.RawValue.Length;
        var digits = written.RawValue.Replace(".", "");
        point += up ? 1 : -1;
        var text = point <= 0 ? "0." + new string('0', -point) + digits
            : point >= digits.Length ? digits + new string('0', point - digits.Length) + ".0"
            : digits.Insert(point, ".");
        text = text.TrimStart('0');
        if (text.StartsWith(".", StringComparison.Ordinal)) text = "0" + text;
        return written with { Kind = LiteralKind.Decimal, RawValue = text };
    }

    // ---- Guard deletion --------------------------------------------------------

    private static void AddIfGuardDeletions(Context ctx, Block block, string targetFqn)
    {
        for (var i = 0; i < block.Statements.Count; i++)
        {
            if (block.Statements[i] is not IfStatement { ElseBlock: null } guard) continue;
            var statements = new List<AstNode>(block.Statements);
            statements.RemoveAt(i);
            Emit(ctx, block, block with { Statements = statements }, MutationOp.GuardDeletion, targetFqn,
                $"if ({TrulicExpressionFormatter.Format(guard.Condition)}) {{ … }}", "(removed)",
                guard.Location, guard.End, edit: source => source.Remove(block, guard));
        }
    }

    private static void AddConditionNegation(Context ctx, AstNode condition, string targetFqn)
    {
        if (HoldsAConditionEdit(condition)) return;
        var negated = new UnaryExpr("!", condition, condition.Location);
        Emit(ctx, condition, negated, MutationOp.ConditionNegation, targetFqn,
            $"if ({TrulicExpressionFormatter.Format(condition)})",
            $"if ({TrulicExpressionFormatter.Format(negated)})",
            edit: source => source.Negate(condition));
    }

    private static bool HoldsAConditionEdit(AstNode node) =>
        node is BinaryExpr binary
            && ClassifyBinaryOperator(binary.Operator) is MutationOp.RelationalSwap or MutationOp.BooleanConnectiveSwap
        || node is UnaryExpr unary && MutationOperatorSeam.IsNegation(unary.Operator)
        || AstWalk.Children(node).Any(HoldsAConditionEdit);

    private static void AddArmGuardDeletions(Context ctx, MatchExpr match, string targetFqn)
    {
        for (var i = 0; i < match.Arms.Count; i++)
        {
            if (match.Arms[i].Guard is not { } guard) continue;
            var arms = new List<MatchArm>(match.Arms);
            arms[i] = arms[i] with { Guard = null };
            var pattern = TrulicExpressionFormatter.Format(match.Arms[i].Pattern);
            var arm = match.Arms[i];
            Emit(ctx, match, match with { Arms = arms }, MutationOp.GuardDeletion, targetFqn,
                $"{pattern} when {TrulicExpressionFormatter.Format(guard)}", pattern,
                edit: source => source.RemoveGuard(arm));
        }
    }

    // ---- Argument and parameter transposition ----------------------------------

    private static void AddArgumentTranspositions(Context ctx, CallExpr call, string targetFqn)
    {
        var receiver = call.Target as MemberAccessExpr;
        (ModuleDecl Module, FunctionDecl Function)? resolved;
        if (receiver is not null)
        {
            if (ctx.Analysis.ReceiverCallParameterSlots(receiver) is not { } slots) return;
            resolved = ctx.AllModules
                .SelectMany(m => m.Declarations.OfType<FunctionDecl>().Select(fn => (Module: m, Function: fn)))
                .Where(c => c.Function.Params.Count == slots.Count
                    && c.Function.Params.Count > 0 && ReferenceEquals(c.Function.Params[0], slots[0]))
                .Select(c => ((ModuleDecl, FunctionDecl)?)c)
                .FirstOrDefault();
        }
        else
        {
            if (ctx.Analysis.Facts.SymbolOf(call.Target) is not Symbol.Declaration declared) return;
            resolved = FunctionNamed(ctx, declared.Module, declared.Name);
        }
        if (resolved is not var (calleeModule, callee)) return;
        var calleeAnalysis = ctx.AnalysisOf(calleeModule);

        var written = new List<AstNode>();
        if (receiver is not null) written.Add(receiver.Object);
        written.AddRange(call.Arguments);
        if (written.Count < 2 || callee.Params.Count != written.Count) return;

        for (var i = 0; i + 1 < written.Count; i++)
        {
            if (!TypeRef.StructurallyEquals(callee.Params[i].Type, callee.Params[i + 1].Type)) continue;
            if (string.Equals(
                    LogicHasher.NormalForm(written[i]), LogicHasher.NormalForm(written[i + 1]),
                    StringComparison.Ordinal))
                continue;
            if (callee.Body is not null
                && CallsNothing(written[i]) && CallsNothing(written[i + 1])
                && !Shadows(calleeAnalysis, callee.Body, callee.Params[i].Name, callee.Params[i + 1].Name)
                && ReadsSymmetrically(calleeAnalysis, CalleeLogic(callee), callee.Params[i].Name, callee.Params[i + 1].Name))
                continue;
            var swappedArguments = new List<AstNode>(written);
            (swappedArguments[i], swappedArguments[i + 1]) = (swappedArguments[i + 1], swappedArguments[i]);
            var swapped = receiver is null
                ? call with { Arguments = swappedArguments }
                : call with
                {
                    Target = receiver with { Object = swappedArguments[0] },
                    Arguments = swappedArguments.Skip(1).ToList(),
                };
            var (first, second) = (written[i], written[i + 1]);
            var intoReceiver = receiver is not null && i == 0;
            Emit(ctx, call, swapped, MutationOp.ArgumentTransposition, targetFqn,
                TrulicExpressionFormatter.Format(call), TrulicExpressionFormatter.Format(swapped),
                edit: source => source.Swap(first, second, intoReceiver, PlainName(ctx, second)));
        }
    }

    private static (ModuleDecl Module, FunctionDecl Function)? FunctionNamed(Context ctx, string module, string name) =>
        ctx.AllModules
            .Where(m => string.Equals(m.Name, module, StringComparison.Ordinal))
            .SelectMany(m => m.Declarations.OfType<FunctionDecl>().Select(fn => (Module: m, Function: fn)))
            .Where(c => string.Equals(c.Function.Name, name, StringComparison.Ordinal))
            .Select(c => ((ModuleDecl, FunctionDecl)?)c)
            .FirstOrDefault();

    private static void AddParameterTranspositions(Context ctx, FunctionDecl function)
    {
        if (function.Body is null) return;
        for (var i = 0; i + 1 < function.Params.Count; i++)
        {
            var first = function.Params[i];
            var second = function.Params[i + 1];
            if (!TypeRef.StructurallyEquals(first.Type, second.Type)) continue;
            if (Shadows(ctx.Analysis, function.Body, first.Name, second.Name)) continue;

            var reads = new List<IdentifierExpr>();
            CollectParameterReads(ctx.Analysis, function.Body, first.Name, second.Name, reads);
            if (reads.Count == 0) continue;
            if (ReadsSymmetrically(ctx.Analysis, [function.Body], first.Name, second.Name)) continue;

            var type = first.Type.Format();
            var (firstName, secondName) = (first.Name, second.Name);
            var (target, from, to) = ($"{ctx.Module.Name}.{function.Name}", first.Location, second.End ?? second.Location);
            var (original, swapped) = ($"({first.Name}: {type}, {second.Name}: {type})", $"({second.Name}: {type}, {first.Name}: {type})");
            if (ctx.Source is not { } source)
            {
                ctx.Results.Add(MutationVariant.Unwritten(
                    target, MutationOp.ParameterTransposition, from, to, original, swapped, ctx.SubjectKind));
                continue;
            }
            var renamed = reads.Select(read => source.Rename(
                read, string.Equals(read.Name, firstName, StringComparison.Ordinal) ? secondName : firstName)).ToList();
            if (ctx.Part is null || renamed.Any(changes => changes is null))
                continue;
            ctx.Results.Add(MutationVariant.Edited(
                new MutationTextEdit(source, ctx.Module, ctx.Declaration!, ctx.Part, [.. renamed.SelectMany(changes => changes!)],
                    [.. reads.Select(read => ((AstNode)read, (AstNode)(read with
                    {
                        Name = string.Equals(read.Name, firstName, StringComparison.Ordinal) ? secondName : firstName,
                    })))]),
                target, MutationOp.ParameterTransposition, from, to, original, swapped, ctx.SubjectKind));
        }
    }

    private static bool Shadows(ModuleAnalysis analysis, Block body, string first, string second)
    {
        var binders = HirReader.After.BindersUnder(
            body, new Dictionary<string, string>(StringComparer.Ordinal), analysis);
        return binders.Contains(first) || binders.Contains(second);
    }

    private static List<AstNode> CalleeLogic(FunctionDecl callee)
    {
        var logic = new List<AstNode> { callee.Body! };
        foreach (var check in callee.Checks)
        {
            logic.Add(check.Condition);
            logic.Add(check.RejectsExpr);
        }
        return logic;
    }

    private static bool ReadsSymmetrically(ModuleAnalysis analysis, IReadOnlyList<AstNode> logic, string first, string second)
    {
        var reads = new List<IdentifierExpr>();
        foreach (var node in logic)
            CollectParameterReads(analysis, node, first, second, reads);
        var swapped = new HashSet<AstNode>(reads, ByReference.Instance);

        string Form(bool swap) => string.Join("|", logic.Select(node => LogicHasher.NormalForm(node, (child, form) => child switch
        {
            IdentifierExpr read when swap && swapped.Contains(read) =>
                form(read with { Name = string.Equals(read.Name, first, StringComparison.Ordinal) ? second : first }),
            BinaryExpr binary when Commutes(analysis, binary) =>
                $"Commuted{binary.Operator}[{string.Join(",", new[] { form(binary.Left), form(binary.Right) }.OrderBy(f => f, StringComparer.Ordinal))}]",
            CallExpr { Target: MemberAccessExpr { MemberName: "equalsIgnoringCase" } member, Arguments: [var other] }
                when CallsNothing(member.Object) && CallsNothing(other) =>
                $"Commuted.equalsIgnoringCase[{string.Join(",", new[] { form(member.Object), form(other) }.OrderBy(f => f, StringComparer.Ordinal))}]",
            _ => null,
        })));

        return string.Equals(Form(swap: false), Form(swap: true), StringComparison.Ordinal);
    }

    private static bool Commutes(ModuleAnalysis analysis, BinaryExpr binary) => binary.Operator switch
    {
        "==" or "!=" => CallsNothing(binary),
        "+" or "*" => analysis.Facts.TypeOf(binary)?.Name.Format() is "Integer" or "Decimal" or "Rational" && CallsNothing(binary),
        _ => false,
    };

    private static bool CallsNothing(AstNode node) =>
        node is not CallExpr && AstWalk.Children(node).All(CallsNothing);

    private static void CollectParameterReads(
        ModuleAnalysis analysis, AstNode node, string first, string second, List<IdentifierExpr> reads)
    {
        if (node is IdentifierExpr id
            && analysis.Facts.SymbolOf(id) is Symbol.Parameter { Name: var name }
            && (string.Equals(name, first, StringComparison.Ordinal) || string.Equals(name, second, StringComparison.Ordinal)))
        {
            reads.Add(id);
        }
        foreach (var child in AstWalk.Children(node))
            CollectParameterReads(analysis, child, first, second, reads);
    }

    // ---- Rejection-kind substitution ------------------------------------------

    private static void AddRejectionSwaps(
        Context ctx, AstNode error, IReadOnlyDictionary<string, string> scope, string targetFqn)
    {
        var reference = ResolveVariantReference(ctx, error, scope);
        if (reference is not { } r) return;

        foreach (var candidate in r.Domain.EffectiveVariants)
        {
            if (string.Equals(candidate.Name, r.VariantName, StringComparison.Ordinal)) continue;
            if (!r.DeclaredNames.Contains(candidate.Name)) continue;
            if (!PayloadSignaturesMatch(r.Payload, candidate.Fields, r.Shape)) continue;

            var replacement = RenameVariant(error, candidate.Name);
            if (replacement is null) continue;
            var name = candidate.Name;
            Emit(ctx, error, replacement, MutationOp.RejectionKindSwap, targetFqn,
                TrulicExpressionFormatter.Format(error), TrulicExpressionFormatter.Format(replacement),
                edit: source => source.Rename(error, name));
        }
    }

    private enum ReferenceShape
    {
        ValueOnly,
        Positional,
        Named,
    }

    private readonly struct VariantReference
    {
        public VariantReference(
            VariantDomain domain, string variantName, IReadOnlyList<FieldDecl> payload,
            ReferenceShape shape, HashSet<string> declaredNames)
        {
            Domain = domain;
            VariantName = variantName;
            Payload = payload;
            Shape = shape;
            DeclaredNames = declaredNames;
        }

        public VariantDomain Domain { get; }
        public string VariantName { get; }
        public IReadOnlyList<FieldDecl> Payload { get; }
        public ReferenceShape Shape { get; }
        public HashSet<string> DeclaredNames { get; }
    }

    private static VariantReference? ResolveVariantReference(
        Context ctx, AstNode node, IReadOnlyDictionary<string, string> scope)
    {
        string? head;
        string? ownerName;
        string variantName;
        ReferenceShape shape;

        switch (node)
        {
            case QualifiedIdentifierExpr q when q.Parts.Count >= 2:
                head = q.Parts[0];
                ownerName = WrittenOwners.PatternUnionOwner(q, ctx.Analysis);
                variantName = q.Parts[q.Parts.Count - 1];
                shape = ReferenceShape.ValueOnly;
                break;
            case IdentifierExpr id when !HirReader.IsWildcard(id):
                head = id.Name;
                ownerName = null;
                variantName = id.Name;
                shape = ReferenceShape.ValueOnly;
                break;
            case CallExpr { Target: IdentifierExpr id }:
                head = id.Name;
                ownerName = null;
                variantName = id.Name;
                shape = ReferenceShape.Positional;
                break;
            case CallExpr { Target: QualifiedIdentifierExpr qt } call when qt.Parts.Count >= 2:
                head = qt.Parts[0];
                ownerName = WrittenOwners.PatternUnionOwner(call, ctx.Analysis);
                variantName = qt.Parts[qt.Parts.Count - 1];
                shape = ReferenceShape.Positional;
                break;
            case ConstructExpr ctor:
            {
                var parts = ctor.Type.Name.Split('.');
                if (parts.Length < 2) return null; // a bare construction names a shape, not a variant
                head = parts[0];
                ownerName = WrittenOwners.PatternUnionOwner(ctor, ctx.Analysis);
                variantName = parts[parts.Length - 1];
                shape = ReferenceShape.Named;
                break;
            }
            default:
                return null;
        }

        if (WrittenOwners.PatternOwnerPrefix(node, ctx.Analysis) is not null) return null;

        if (scope.ContainsKey(head)) return null;
        if (ctx.BoundNames.Contains(head)) return null;
        if (ownerName is null && ctx.VisibleFunctionNames.Contains(variantName)) return null;

        VariantDomain? domain;
        if (ownerName is not null)
        {
            domain = SingleDomainNamed(ctx, ownerName);
            if (domain is null || !domain.Declares(variantName)) return null;
        }
        else
        {
            domain = SingleDomainDeclaring(ctx, variantName);
            if (domain is null) return null;
        }

        var payload = domain.PayloadOf(variantName);
        if (payload is null) return null;
        if (shape == ReferenceShape.ValueOnly && payload.Count != 0) return null;

        var declared = DeclaredVariantNames(ctx, domain);
        if (declared is null || !declared.Contains(variantName)) return null;

        return new VariantReference(domain, variantName, payload, shape, declared);
    }

    private static bool DefinesAliasRejection(AstNode declaration, AstNode rejectsExpr) =>
        declaration is TypeAliasDecl && RejectionForms.Resolve(rejectsExpr) is { Owner: null };

    private static VariantDomain? SingleDomainNamed(Context ctx, string ownerName)
    {
        VariantDomain? found = null;
        foreach (var domain in ctx.Domains.Visible)
        {
            if (!string.Equals(domain.Name, ownerName, StringComparison.Ordinal)) continue;
            if (found is not null) return null; // ambiguous — decline
            found = domain;
        }
        // `reject WireId.OutOfRange;` names an alias's own rejections (#751).
        return found ?? ctx.Domains.AliasRejectionsOf(ownerName);
    }

    private static VariantDomain? SingleDomainDeclaring(Context ctx, string variantName)
    {
        VariantDomain? found = null;
        var (caseDomains, caseRejections) = ctx.Domains.CaseCandidates(variantName);
        foreach (var domain in caseDomains.Concat(caseRejections))
        {
            if (found is not null) return null; // ambiguous — decline
            found = domain;
        }
        return found;
    }

    private static HashSet<string>? DeclaredVariantNames(Context ctx, VariantDomain domain)
    {
        if (domain.DeclaringModule is null) return null;
        foreach (var m in ctx.AllModules)
        {
            if (!string.Equals(m.Name, domain.DeclaringModule, StringComparison.Ordinal)) continue;
            foreach (var decl in m.Declarations)
            {
                var variants = decl switch
                {
                    UnionDecl u when string.Equals(u.Name, domain.Name, StringComparison.Ordinal)
                        => u.Variants,
                    EnumDecl en when string.Equals(en.Name, domain.Name, StringComparison.Ordinal)
                        => en.Variants,
                    ErrorDecl e when string.Equals(e.Name, domain.Name, StringComparison.Ordinal)
                        => e.Variants,
                    _ => null,
                };
                var checks = decl switch
                {
                    TypeAliasDecl alias => (alias.Name, alias.Checks),
                    _ => AliasRejectionKinds.CheckedRecordOf(decl) is { } record ? (record.Name, record.Checks) : default,
                };
                if (domain.IsAliasRejection && checks.Checks is not null
                    && string.Equals(checks.Name, domain.Name, StringComparison.Ordinal))
                    return [.. checks.Checks
                        .Select(c => RejectionForms.Resolve(c.RejectsExpr))
                        .Where(f => f is { Owner: null })
                        .Select(f => f!.Value.Variant)];
                if (variants is null) continue;
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var v in variants) names.Add(v.Name);
                return names;
            }
            return null;
        }
        return null;
    }

    private static bool PayloadSignaturesMatch(
        IReadOnlyList<FieldDecl> original, IReadOnlyList<FieldDecl> candidate, ReferenceShape shape)
    {
        if (original.Count != candidate.Count) return false;
        switch (shape)
        {
            case ReferenceShape.ValueOnly:
                return original.Count == 0;
            case ReferenceShape.Positional:
                for (var i = 0; i < original.Count; i++)
                    if (!TypeRef.StructurallyEquals(original[i].Type, candidate[i].Type))
                        return false;
                return true;
            case ReferenceShape.Named:
                foreach (var field in original)
                {
                    FieldDecl? match = null;
                    foreach (var c in candidate)
                    {
                        if (!string.Equals(c.Name, field.Name, StringComparison.Ordinal)) continue;
                        match = c;
                        break;
                    }
                    if (match is null || !TypeRef.StructurallyEquals(field.Type, match.Type))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }

    private static AstNode? RenameVariant(AstNode node, string newName)
    {
        switch (node)
        {
            case QualifiedIdentifierExpr q:
            {
                var parts = new List<string>(q.Parts);
                parts[parts.Count - 1] = newName;
                return q with { Parts = parts };
            }
            case IdentifierExpr id:
                return id with { Name = newName };
            case CallExpr { Target: IdentifierExpr id } call:
                return call with { Target = id with { Name = newName } };
            case CallExpr { Target: QualifiedIdentifierExpr qt } call:
            {
                var parts = new List<string>(qt.Parts);
                parts[parts.Count - 1] = newName;
                return call with { Target = qt with { Parts = parts } };
            }
            case ConstructExpr ctor:
            {
                var parts = ctor.Type.Name.Split('.');
                parts[parts.Length - 1] = newName;
                return ctor with { Type = ctor.Type with { Name = string.Join(".", parts) } };
            }
            default:
                return null;
        }
    }

    // ---- Arrow edits (#744) ---------------------------------------------------

    private static void AddArrowEdits(Context ctx, AstNode declaration)
    {
        var (name, transitions, stateUnion) = declaration switch
        {
            UnionDecl { Transitions: { } t } union => (union.Name, t, union.Name),
            ShapeDecl { Transitions: { } t } shape => (shape.Name, t, FieldTypeName(shape.Fields, t.TargetField)),
            EntityDecl { Transitions: { } t } entity => (entity.Name, t, FieldTypeName(entity.Fields, t.TargetField)),
            _ => (null, null, null),
        };
        if (name is null || transitions is null) return;
        var targetFqn = $"{ctx.Module.Name}.{name}";
        var domain = stateUnion is null ? null : SingleDomainNamed(ctx, stateUnion);

        var cases = TransitionTargets.EnteredCasesOf(ctx.Analysis);
        var chained = new HashSet<TransitionEntry>();
        foreach (var entry in transitions.Entries)
            if (TransitionChains.IsGuarded(entry) || entry.OtherwiseRejects is not null)
                chained.Add(entry);
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                if (TransitionFacts.ArrowsOf(group, fact.Name).Any(pair => pair.Arrow.Guard is not null))
                    chained.Add(fact);

        // A fact's arrows (#744) are edited as a transition's are.
        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
        {
            // An inherited arrow (#744, Q5) is edited in its union's block.
            if (entry.Arrows.Any(arrow => arrow.Inherited)) continue;
            for (var i = 0; i < entry.Arrows.Count; i++)
            {
                var arrow = entry.Arrows[i];
                if (domain is not null && arrow.TargetVariant is { } target
                    && (chained.Contains(entry) || !TransitionChains.IsPlain(arrow, cases: cases)))
                    AddArrowTargetSwap(ctx, domain, arrow, target, targetFqn);

                if (arrow.Guard is { } guard)
                {
                    var written = TrulicExpressionFormatter.Format(guard);
                    Emit(ctx, arrow, arrow with { Guard = null }, MutationOp.ArrowGuardEdit, targetFqn,
                        ArrowText(arrow), ArrowText(arrow with { Guard = null }),
                        guard.Location, guard.End, edit: source => source.RemoveGuard(arrow));
                    var negated = new UnaryExpr("!", guard, guard.Location);
                    Emit(ctx, guard, negated, MutationOp.ArrowGuardEdit, targetFqn,
                        $"when {written}", $"when {TrulicExpressionFormatter.Format(negated)}",
                        edit: source => source.Negate(guard));
                }

                for (var j = i + 1; j < entry.Arrows.Count; j++)
                {
                    if (!ShareASource(entry.Arrows[j], arrow))
                        continue;
                    if (TransitionChains.IsPlain(arrow, cases: cases) && TransitionChains.IsPlain(entry.Arrows[j], cases: cases))
                        break;
                    var arrows = new List<TransitionArrow>(entry.Arrows);
                    (arrows[i], arrows[j]) = (arrows[j], arrows[i]);
                    var later = entry.Arrows[j];
                    Emit(ctx, entry, entry with { Arrows = arrows }, MutationOp.ArrowReorder, targetFqn,
                        $"{ArrowText(arrow)}; {ArrowText(later)}",
                        $"{ArrowText(later)}; {ArrowText(arrow)}",
                        arrow.Location, later.End, edit: source => source.Swap(arrow, later));
                    break;
                }
            }
        }
    }

    private static bool ShareASource(TransitionArrow a, TransitionArrow b) =>
        a.FromAny || b.FromAny
            ? !a.FromInit && !b.FromInit
            : TransitionChains.SourcesOf(a).Intersect(TransitionChains.SourcesOf(b)).Any();

    private static string? FieldTypeName(IReadOnlyList<FieldDecl> fields, string? field)
    {
        if (field is null) return null;
        foreach (var f in fields)
            if (string.Equals(f.Name, field, StringComparison.Ordinal))
                return f.Type.TypeArgs.Count == 0 ? f.Type.Name : null;
        return null;
    }

    private static void AddArrowTargetSwap(
        Context ctx, VariantDomain domain, TransitionArrow arrow, AstNode target, string targetFqn)
    {
        var variantName = target switch
        {
            IdentifierExpr id when !HirReader.IsWildcard(id) => id.Name,
            QualifiedIdentifierExpr q when q.Parts.Count == 2
                && string.Equals(q.Parts[0], domain.Name, StringComparison.Ordinal) => q.Parts[1],
            _ => null,
        };
        if (variantName is null || domain.PayloadOf(variantName) is not { Count: 0 }) return;
        var declared = DeclaredVariantNames(ctx, domain);
        if (declared is null) return;

        var order = new List<string>();
        foreach (var v in domain.EffectiveVariants)
            if (v.Fields.Count == 0 && declared.Contains(v.Name))
                order.Add(v.Name);
        var index = order.IndexOf(variantName);
        if (index < 0 || order.Count < 2) return;
        var next = order[(index + 1) % order.Count];
        var replacement = RenameVariant(target, next);
        if (replacement is null) return;
        Emit(ctx, target, replacement, MutationOp.ArrowTargetSwap, targetFqn,
            ArrowText(arrow), ArrowText(arrow with { TargetVariant = replacement }),
            edit: source => source.Rename(target, next));
    }

    private static string ArrowText(TransitionArrow arrow)
    {
        var sources = string.Join(", ", TransitionChains.SourcesOf(arrow));
        var target = arrow.TargetVariant is { } t ? TrulicExpressionFormatter.Format(t)
            : arrow.WithUpdates.Count > 0
                ? "with { " + string.Join(", ", arrow.WithUpdates.Select(update =>
                    $"{string.Join(".", update.Path)}: {TrulicExpressionFormatter.Format(update.Value)}")) + " }"
                : "unchanged";
        return arrow.Guard is { } guard
            ? $"{sources} => {target} when {TrulicExpressionFormatter.Format(guard)}"
            : $"{sources} => {target}";
    }

    // ---- Emission -------------------------------------------------------------

    private static void Emit(
        Context ctx, AstNode target, AstNode intended, MutationOp op, string targetFqn,
        string original, string replacementText, Func<MutationSource, IReadOnlyList<Syntax.Tree.TextChange>?> edit,
        string? removedOperand = null, string? removedConnective = null) =>
        Emit(ctx, target, intended, op, targetFqn, original, replacementText, target.Location, target.End, edit,
            removedOperand, removedConnective);

    /// <summary>Adds the variant that <paramref name="edit"/> writes as an edit of the module's text, in the part of
    /// the declaration that holds <paramref name="target"/>; its new parse must read <paramref name="intended"/> in
    /// the place of <paramref name="target"/> (<see cref="MutationTextEdit.Intended"/>). A site whose edit is null, because the parser made it up
    /// and it has no text of its own, gets no variant. Without the text, the variant names the mutation and has no
    /// module (<see cref="MutationVariant.Unwritten"/>).</summary>
    private static void Emit(
        Context ctx, AstNode target, AstNode intended, MutationOp op, string targetFqn,
        string original, string replacementText, SourceLocation location, SourceLocation? end,
        Func<MutationSource, IReadOnlyList<Syntax.Tree.TextChange>?> edit,
        string? removedOperand = null, string? removedConnective = null)
    {
        if (ctx.Source is not { } source)
        {
            ctx.Results.Add(MutationVariant.Unwritten(
                targetFqn, op, location, end, original, replacementText, ctx.SubjectKind, removedOperand, removedConnective));
            return;
        }
        if (edit(source) is not { } changes || PartOf(ctx, source, target, changes) is not { } part)
            return;
        ctx.Results.Add(MutationVariant.Edited(
            new MutationTextEdit(source, ctx.Module, ctx.Declaration!, part, changes, [(target, intended)]),
            targetFqn, op, location, end, original, replacementText, ctx.SubjectKind, removedOperand, removedConnective));
    }

    /// <summary>The part of the declaration in hand that <paramref name="changes"/> edit: the part of the code root,
    /// or else, in a transition, the written node <paramref name="target"/> when its text holds every change.</summary>
    private static MutationEditedPart? PartOf(
        Context ctx, MutationSource source, AstNode target, IReadOnlyList<Syntax.Tree.TextChange> changes)
    {
        ctx.Copies.TryGetValue(target, out var copies);
        if (ctx.Part is { } part)
            return copies is null ? part : null;
        if (source.Written(target) is not { } written
            || changes.Any(change => change.Span.Start < written.Span.Start || change.Span.End > written.Span.End))
            return null;
        return new MutationEditedPart.Splice(target, copies ?? []);
    }

    internal static MutationSubjectKind SubjectKindOf(AstNode declaration) => declaration switch
    {
        FunctionDecl => MutationSubjectKind.Function,
        TypeAliasDecl => MutationSubjectKind.TypeAlias,
        ShapeDecl => MutationSubjectKind.Shape,
        EntityDecl => MutationSubjectKind.Entity,
        UnionDecl => MutationSubjectKind.Union,
        _ => MutationSubjectKind.Unknown,
    };

    private static HashSet<string> VisibleFunctionNames(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var decl in module.Declarations)
            if (decl is FunctionDecl fn) names.Add(fn.Name);
        foreach (var import in module.Imports)
        {
            foreach (var m in allModules)
            {
                if (!string.Equals(m.Name, import.ModulePath, StringComparison.Ordinal)) continue;
                foreach (var decl in m.Declarations)
                    if (decl is FunctionDecl fn) names.Add(fn.Name);
                break;
            }
        }
        return names;
    }

    private sealed class Context
    {
        public MutationSubjectKind SubjectKind { get; set; }

        public HashSet<AstNode> Claimed { get; set; } = new(ByReference.Instance);

        /// <summary>The parameters and locals of the declaration in hand (<see cref="LocalNamesOf"/>).</summary>
        public HashSet<string> LocalNames { get; set; } = new(StringComparer.Ordinal);

        public Dictionary<AstNode, List<AstNode>> Copies { get; set; } = new(ByReference.Instance);

        /// <summary>The text of the module, when the caller gave it.</summary>
        public MutationSource? Source { get; init; }

        public AstNode? Declaration { get; set; }

        /// <summary>The part of <see cref="Declaration"/> that holds the code root of the sites in hand, or null
        /// when a text edit does not change it yet.</summary>
        public MutationEditedPart? Part { get; set; }

        public Context(
            ModuleDecl module, IReadOnlyList<ModuleDecl> allModules, ModuleAnalysis analysis,
            VariantDomainIndex domains, ISet<string> boundNames, HashSet<string> visibleFunctionNames)
        {
            Module = module;
            AllModules = allModules;
            Analysis = analysis;
            Domains = domains;
            BoundNames = boundNames;
            VisibleFunctionNames = visibleFunctionNames;
            foreach (var domain in domains.Domains)
                foreach (var variant in domain.EffectiveVariants)
                    VariantNames.Add(variant.Name);
        }

        public ModuleDecl Module { get; }
        public IReadOnlyList<ModuleDecl> AllModules { get; }
        public ModuleAnalysis Analysis { get; }

        private readonly Dictionary<ModuleDecl, ModuleAnalysis> _imported = new(ByReference.Instance);

        public ModuleAnalysis AnalysisOf(ModuleDecl module)
        {
            if (ReferenceEquals(module, Module)) return Analysis;
            if (!_imported.TryGetValue(module, out var analysis))
                _imported[module] = analysis = ModuleAnalysis.Build(module, AllModules);
            return analysis;
        }

        public VariantDomainIndex Domains { get; }
        public ISet<string> BoundNames { get; }
        public HashSet<string> VisibleFunctionNames { get; }

        public HashSet<string> VariantNames { get; } = new(StringComparer.Ordinal);
        public List<MutationVariant> Results { get; } = new();
    }
}
