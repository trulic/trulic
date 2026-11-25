using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Analysis.Mutation;

/// <summary>
/// The pure variant-generation core of mutation analysis (ADR-0019): derive
/// every <see cref="MutationVariant"/> of a module's EXECUTABLE logic. Sites
/// enumerate ONLY under <see cref="CodeRootEnumerator"/> roots, walked through
/// the binder's own <see cref="BoundSites"/> traversal — specification
/// expressions (verify rows, <c>example</c> values,
/// <c>@Tag(…)</c> arguments) are never mutated, because
/// <see cref="ExpressionRootEnumerator"/>'s extra roots are deliberately not
/// consulted: mutating the oracle would test the test.
/// <para>
/// Applicability is TYPE-AWARE through <see cref="ExpressionTypes"/> and the
/// binder's other facts (<see cref="VariantDomains"/>,
/// <see cref="BoundNames"/>): an edit whose validity cannot be positively
/// determined is DECLINED — the site generates nothing — never guessed at.
/// Generation is a pure, deterministic function of the analyzed modules: no
/// I/O, no randomness, no time, and a stable output order (declaration order,
/// then traversal order, then catalog order).
/// </para>
/// </summary>
internal static class MutationVariantGenerator
{
    /// <summary>Generate the variants of a single self-contained module.</summary>
    public static IReadOnlyList<MutationVariant> Generate(ModuleDecl module) =>
        Generate(module, new[] { module });

    /// <summary>Generate the variants of <paramref name="module"/> resolved
    /// against its import closure <paramref name="allModules"/>.</summary>
    public static IReadOnlyList<MutationVariant> Generate(
        ModuleDecl module, IReadOnlyList<ModuleDecl> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        // Built once here and handed down: BuildIndex rebuilds the module
        // lookup from the set when handed null, which is project-wide work at
        // a per-run call site (ProjectWideWorkPlacementTests).
        var moduleLookup = UfcsRewriter.BuildModuleLookup(allModules);
        var ctx = new Context(
            module,
            allModules,
            ModuleAnalysis.Build(module, allModules),
            VariantDomains.BuildIndex(module, allModules, moduleLookup),
            BoundNames.OfModule(module, allModules),
            VisibleFunctionNames(module, allModules));

        foreach (var declaration in module.Declarations)
        {
            ctx.SubjectKind = SubjectKindOf(declaration);
            var inherited = InheritedRoots(declaration);
            ctx.Copies = ClauseCopies(declaration);
            foreach (var root in CodeRootEnumerator.Enumerate(module, declaration, allModules))
            {
                if (inherited.Contains(root.Node)) continue;
                IReadOnlyList<BinaryExpr> checkOperandDropSites = [];
                if (root.Kind == CodeRootKind.CheckCondition)
                {
                    AddSoleCheckDrop(ctx, root.Node, root.TargetFqn);
                    checkOperandDropSites = CheckOperandDropSites(root.Node);
                }
                // A rejection payload's TOP node is the rejection-kind position;
                // its interior (payload arguments) is ordinary executable code and
                // falls through to the site walk below.
                // An alias check's bare name DEFINES an inline rejection
                // (#751): renaming it there is not an edit of the kind a
                // value rejects with, so only its uses are swapped.
                if (root.Kind == CodeRootKind.RejectionPayload
                    && !DefinesAliasRejection(declaration, root.Node))
                    AddRejectionSwaps(ctx, root.Node, root.Scope, root.TargetFqn);

                // Sites in an arm the emitter drops are not filtered out with
                // MatchArmSubsumption.LiveArms: this walks the written tree,
                // which lacks the rewrite's coverage annotations, so it would
                // keep an arm a numeric cover or a Boolean pair drops. Each
                // variant is judged on the normalized tree instead: the proof
                // tier encodes only the arms the emitter keeps and the sampler
                // runs first match, so an edit in a dropped arm changes nothing
                // either reads, and it is judged equivalent, not a survivor.
                var sites = WrittenSites(
                    BoundSites.CollectMemberOperations(root, ctx.Analysis, node => IsCandidate(ctx, node)), root.Node);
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
                AddParameterTranspositions(ctx, function);
            AddArrowEdits(ctx, declaration);
        }

        return ctx.Results;
    }

    /// <summary>
    /// The roots of a decorating block (#744, Q5) that are not the shape's to
    /// mutate: an inherited arrow's target is the union's (its guards and
    /// checks are not on the shape at all), and the shape's own clauses are
    /// mutated once, where they are written (the first arrow of the first
    /// overload of the transition), with every copy on the other arrows and
    /// overloads edited alike (<see cref="ClauseCopies"/>).
    /// </summary>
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

    /// <summary>
    /// Each node of a decorating block's own clauses where they are written
    /// (#744, Q5), with the same node on every copy of them, on the other
    /// arrows of the transition and on its other overloads
    /// (<see cref="TransitionArrow.ClauseCopy"/>): the block's clause is one
    /// clause, so the variant that edits it edits every copy, and a row
    /// through any arrow of any overload tells it apart.
    /// </summary>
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

    /// <summary>
    /// The sites of <paramref name="root"/>, each on the node the author wrote.
    /// BoundSites rebuilds a root that mentions <c>self</c>
    /// (<c>SelfFieldNormalizer</c>), and module rewriting finds a node by
    /// identity, so a site of the rebuilt tree moves to its written
    /// counterpart. The rebuild changes only a <c>self.X</c> read, which is
    /// no site.
    /// </summary>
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

    /// <summary>
    /// The values another operator owns, so
    /// <see cref="MutationOp.VariantValueStep"/> leaves them alone: a table
    /// cell and its row patterns, a match arm's result, a rejection kind, an
    /// arrow's target, a call's target, and a Boolean literal that is an
    /// operand, a condition or a guard.
    /// </summary>
    private static HashSet<AstNode> ClaimedValues(IReadOnlyList<BoundSite> sites, CodeRoot root)
    {
        var claimed = new HashSet<AstNode>(ByReference.Instance);
        if (root.Kind is CodeRootKind.RejectionPayload or CodeRootKind.TransitionTarget) claimed.Add(root.Node);
        // An arrow's guard, a check's condition and an `if`'s condition are
        // that guard's, check's or condition's own edit: a literal's flip
        // would repeat it, or force the guard or the check.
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
                // A Boolean literal operand is the operator's to edit:
                // `x == true` to `x == false` is the swap to `!=`.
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

    /// <summary>
    /// Dispatch one selected site to the edit operators that claim its node
    /// kind. This switch is the "claimed by an edit operator" side of the
    /// mutation convergence gate: a new operator-bearing node kind must gain a
    /// case here (or an allow-list reason there) before it can ship.
    /// </summary>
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
                        TrulicExpressionFormatter.Format(una.Operand));
                }
                break;
            case RoundedExpr rounded:
                if (MutationOperatorSeam.Rewrite(MutationOp.RoundingModeFlip, rounded.RoundingMode)
                    is { } flippedMode)
                {
                    Emit(ctx, rounded, rounded with { RoundingMode = flippedMode },
                        MutationOp.RoundingModeFlip, root.TargetFqn, rounded.RoundingMode, flippedMode);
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
            && ExpressionTypes.CollectionLambdaResult(selector, element, site, ctx.Analysis) is { } selectorResult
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
                $"{target}({selectorText})");
            return;
        }
        if (operation is not { IsAccepted: true, Signature: not null }) return;
        var member = operation.Member;
        var signature = operation.Signature;

        AstNode? replacement = signature.MutationKind switch
        {
            IntrinsicMutationKind.ReplaceMember => RenameMember(site.Node, signature.MutationMember!),
            IntrinsicMutationKind.ReplaceWithReceiver =>
                UnwrapReceiver(member.Object, operation.AliasHops),
            IntrinsicMutationKind.ReplaceWithHead => RenameMember(site.Node, "Head"),
            IntrinsicMutationKind.ReverseResult =>
                new MemberAccessExpr(site.Node, "Reverse", site.Node.Location),
            // `xs.join(sep)` → `xs.Reverse.join(sep)`: the parts in the other
            // order, so a row with two different parts tells them apart. A
            // receiver that is always `[]` has no order, and reversing it
            // loses the contract that types the literal.
            IntrinsicMutationKind.ReverseReceiver
                when site.Node is CallExpr joined && !ListBuilders.AlwaysEmpty(member.Object) =>
                joined with
                {
                    Target = new MemberAccessExpr(
                        new MemberAccessExpr(member.Object, "Reverse", member.Object.Location),
                        member.MemberName, member.Location),
                },
            // `a.equalsIgnoringCase(b)` → `a == b` over both operands' `String`
            // bases, since `==` keeps an alias apart from its base (TRULIC2094):
            // a row set whose inputs never differ in case cannot tell them apart.
            IntrinsicMutationKind.ReplaceWithEquality
                when site.Node is CallExpr { Arguments: [var other] }
                     && operation.ArgumentTypes[0] is { } otherType
                     && ctx.Analysis.ResolveBaseType(otherType) is { } otherBase =>
                new BinaryExpr(
                    UnwrapReceiver(member.Object, operation.AliasHops), "==",
                    UnwrapReceiver(other, otherBase.AliasHops), site.Node.Location),
            _ => null,
        };
        if (replacement is not null)
        {
            Emit(
                ctx,
                site.Node,
                replacement,
                MutationOp.IntrinsicCallReplacement,
                targetFqn,
                TrulicExpressionFormatter.Format(site.Node),
                TrulicExpressionFormatter.Format(replacement));
        }

        // Same-typed argument transposition for binary integer remainder intrinsics
        // (`a.mod(b)` -> `b.mod(a)`, `a.rem(b)` -> `b.rem(a)`), never swapping to `/`.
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
                TrulicExpressionFormatter.Format(transposed));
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
            MutationOp.CheckOperandDrop, targetFqn, original, "true", removedOperand: original);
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
            removedConnective: binary.Operator);
        Emit(ctx, binary, binary.Left, MutationOp.CheckOperandDrop, targetFqn,
            original, TrulicExpressionFormatter.Format(binary.Left), removedOperand: $"{binary.Operator} {right}",
            removedConnective: binary.Operator);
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

        // An arithmetic swap must keep the expression's TYPE as well as its
        // operand domain, positively determined per operand. Relational and
        // boolean swaps keep both, so their validity is inherited from the
        // original expression.
        if (op == MutationOp.ArithmeticSwap)
        {
            var leftBase = ExpressionTypes.BaseTypeOf(bin.Left, scope, ctx.Analysis);
            var rightBase = ExpressionTypes.BaseTypeOf(bin.Right, scope, ctx.Analysis);
            if (!SwapKeepsTheType(bin.Operator, replacement, leftBase, rightBase))
            {
                if (MutationOperatorSeam.TypeKeepingFallback(op.Value, bin.Operator) is not { } fallback
                    || !SwapKeepsTheType(bin.Operator, fallback, leftBase, rightBase))
                    return;
                replacement = fallback;
            }
        }

        Emit(ctx, bin, bin with { Operator = replacement }, op.Value, targetFqn,
            bin.Operator, replacement);
    }

    private static MutationOp? ClassifyBinaryOperator(string op) => op switch
    {
        "<" or "<=" or ">" or ">=" or "==" or "!=" => MutationOp.RelationalSwap,
        "+" or "-" or "*" or "/" => MutationOp.ArithmeticSwap,
        "&&" or "||" or "and" or "or" => MutationOp.BooleanConnectiveSwap,
        _ => null,
    };

    /// <summary>
    /// Whether swapping <paramref name="op"/> for <paramref name="replacement"/>
    /// leaves the expression denoting a value of the SAME type.
    /// <para>
    /// A temporal operand pair is asked of the table that owns temporal
    /// arithmetic. That table answers exactly this question: what does an
    /// operator over this pair denote. So <c>Duration + Duration</c> yields a
    /// variant, because both operators denote a <c>Duration</c>.
    /// <c>Instant - Instant</c> does not, because no instant adds to another.
    /// #796 retired the flat exclusion that answered "no" for every window.
    /// </para>
    /// </summary>
    private static bool SwapKeepsTheType(
        string op, string replacement, string? left, string? right)
    {
        var before = ExpressionTypes.ClassifyTemporalArithmetic(op, left, right);
        var after = ExpressionTypes.ClassifyTemporalArithmetic(replacement, left, right);
        if (before.IsTemporal || after.IsTemporal)
        {
            return before.Result is not null
                && string.Equals(before.Result, after.Result, StringComparison.Ordinal);
        }

        var original = ExpressionTypes.ClassifyScalarArithmetic(op, left, right).Result;
        return original is not null
            && original == ExpressionTypes.ClassifyScalarArithmetic(replacement, left, right).Result;
    }

    // ---- Decision-table cell flips --------------------------------------------

    /// <summary>
    /// Flip each output cell to the ADJACENT value within the cell's resolved
    /// type, where that type is enumerable: a Boolean literal flips, a union
    /// variant steps to the next declared variant whose payload has the same
    /// shape (cyclically, in declared order; <see cref="AddVariantStep"/>).
    /// Any cell whose type cannot be positively determined — a computed
    /// result, a variant with no same-shaped sibling, a plain numeric — is
    /// declined.
    /// </summary>
    private static void AddTableCellFlips(
        Context ctx, TableExpr table, IReadOnlyDictionary<string, string> scope, string targetFqn)
    {
        foreach (var row in table.Rows)
            AddEnumerableValueStep(ctx, row.Result, scope, targetFqn, MutationOp.TableCellFlip);
    }

    // ---- Match-arm result steps ------------------------------------------------

    /// <summary>
    /// Step each <c>match</c> arm's RESULT the same way
    /// <see cref="AddTableCellFlips"/> steps a decision-table output cell: a
    /// Boolean literal flips, and a union variant moves to the next declared
    /// variant whose payload has the same shape, cyclically. An arm is a
    /// one-column row, so only the operator name differs.
    /// <para>
    /// The arm's own scope — the outer scope extended with the pattern's
    /// payload bindings — is what a result resolves against, so the scopes come
    /// from <see cref="BoundSites.BranchResults"/> rather than from the match's
    /// enclosing site: an arm that BINDS a name spelled like a variant
    /// (<c>Some(Normal) =&gt; Normal</c>) must decline, and only the arm scope
    /// says so. A body whose type cannot be positively determined — a variant
    /// with no same-shaped sibling, a call, a non-Boolean literal, a computed
    /// expression — is declined by the cell mechanism itself.
    /// </para>
    /// </summary>
    private static void AddMatchArmResultSteps(
        Context ctx, MatchExpr match, BoundSite site, string targetFqn)
    {
        foreach (var branch in BoundSites.BranchResults(
            match, site.Scope, site.Types, ctx.Analysis))
        {
            // The parser wraps an expression-bodied arm in an ExprStatement. A
            // block-bodied arm is a Block, which carries no single result THIS
            // operator reads: a variant its statements return is a value, and
            // VariantValueStep steps it (MutationMatchArmTests.BlockBodiedArm_DeclinesTheStep).
            var result = branch.Node is ExprStatement wrapped ? wrapped.Expression : branch.Node;
            AddEnumerableValueStep(
                ctx, result, branch.Scope, targetFqn, MutationOp.MatchArmResultStep);
        }
    }

    /// <summary>
    /// Step an enumerable value: flip a Boolean literal, or step a written
    /// variant to its next same-shaped sibling.
    /// </summary>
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
            literal.RawValue, flipped);
    }

    /// <summary>
    /// Step a written variant to the next DECLARED variant of its union whose
    /// payload has the same shape, cyclically, keeping the written payload
    /// arguments. The step is the same in a table cell, a match arm result and
    /// any other value position; only the operator name says where it landed.
    /// </summary>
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
            TrulicExpressionFormatter.Format(cell), TrulicExpressionFormatter.Format(replacement));
    }

    // ---- Rounding precision steps ----------------------------------------------

    /// <summary>
    /// Step a grid exponent within its host width, or a literal increment
    /// to a tenth and to ten times itself. Every variant is retyped.
    /// </summary>
    private static void AddRoundingDigitSteps(Context ctx, RoundedExpr rounded, string targetFqn)
    {
        if (rounded.Increment is null)
        {
            var places = rounded.DecimalPlaces;
            foreach (var step in new[] { (long)places - 1, (long)places + 1 })
            {
                if (step is < 0 or > int.MaxValue) continue;
                Emit(ctx, rounded, rounded with { DecimalPlaces = (int)step }, MutationOp.RoundingDigitStep,
                    targetFqn, $"to {places}", $"to {step}");
            }
            return;
        }

        if (rounded.Increment is not LiteralExpr literal) return;
        foreach (var up in new[] { false, true })
        {
            var stepped = IncrementLiteral(literal, up);
            Emit(ctx, rounded, rounded with { Increment = stepped }, MutationOp.RoundingDigitStep,
                targetFqn, $"by {literal.RawValue}", $"by {stepped.RawValue}");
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

    /// <summary>Remove each <c>if</c> statement without <c>else</c> from the
    /// block, with its body: the guard and the exit it takes are gone.</summary>
    private static void AddIfGuardDeletions(Context ctx, Block block, string targetFqn)
    {
        for (var i = 0; i < block.Statements.Count; i++)
        {
            if (block.Statements[i] is not IfStatement { ElseBlock: null } guard) continue;
            var statements = new List<AstNode>(block.Statements);
            statements.RemoveAt(i);
            Emit(ctx, block, block with { Statements = statements }, MutationOp.GuardDeletion, targetFqn,
                $"if ({TrulicExpressionFormatter.Format(guard.Condition)}) {{ … }}", "(removed)",
                guard.Location, guard.End);
        }
    }

    /// <summary>Negate the condition of an <c>if</c> with an <c>else</c> when
    /// no other edit reaches the branch choice: a comparison, a connective and
    /// a negation each have their own.</summary>
    private static void AddConditionNegation(Context ctx, AstNode condition, string targetFqn)
    {
        if (HoldsAConditionEdit(condition)) return;
        var negated = new UnaryExpr("!", condition, condition.Location);
        Emit(ctx, condition, negated, MutationOp.ConditionNegation, targetFqn,
            $"if ({TrulicExpressionFormatter.Format(condition)})",
            $"if ({TrulicExpressionFormatter.Format(negated)})");
    }

    private static bool HoldsAConditionEdit(AstNode node) =>
        node is BinaryExpr binary
            && ClassifyBinaryOperator(binary.Operator) is MutationOp.RelationalSwap or MutationOp.BooleanConnectiveSwap
        || node is UnaryExpr unary && MutationOperatorSeam.IsNegation(unary.Operator)
        || AstWalk.Children(node).Any(HoldsAConditionEdit);

    /// <summary>Drop each match arm's <c>when</c> guard, so the arm takes every
    /// input its pattern matches. The variant's span is the whole match: a row
    /// that the guard sent to another arm reaches the edit too, and it is the
    /// row most likely to tell the deletion apart.</summary>
    private static void AddArmGuardDeletions(Context ctx, MatchExpr match, string targetFqn)
    {
        for (var i = 0; i < match.Arms.Count; i++)
        {
            if (match.Arms[i].Guard is not { } guard) continue;
            var arms = new List<MatchArm>(match.Arms);
            arms[i] = arms[i] with { Guard = null };
            var pattern = TrulicExpressionFormatter.Format(match.Arms[i].Pattern);
            Emit(ctx, match, match with { Arms = arms }, MutationOp.GuardDeletion, targetFqn,
                $"{pattern} when {TrulicExpressionFormatter.Format(guard)}", pattern);
        }
    }

    // ---- Argument and parameter transposition ----------------------------------

    /// <summary>
    /// Swap each adjacent pair of arguments whose two parameters the callee
    /// declares with the same type. Only a call the binder resolved to a
    /// declared function qualifies. Two arguments written alike decline,
    /// because their swap is the original, and so does a pair the callee reads
    /// symmetrically (<see cref="ReadsSymmetrically"/>), whose swap computes
    /// the same value.
    /// </summary>
    private static void AddArgumentTranspositions(Context ctx, CallExpr call, string targetFqn)
    {
        // A receiver call (`p.Diff(q)`) passes its receiver as the first
        // argument, so the receiver takes part in the swap.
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
            if (ctx.Analysis.Typed.SymbolOf(call.Target) is not Symbol.Declaration declared) return;
            resolved = FunctionNamed(ctx, declared.Module, declared.Name);
        }
        if (resolved is not var (calleeModule, callee)) return;
        // The callee's nodes are typed by its own module's analysis: an
        // imported callee's reads are not in this module's table.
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
            // Arguments that call run in order, and the first rejection
            // wins, so a symmetric callee does not make their swap the
            // original.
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
            Emit(ctx, call, swapped, MutationOp.ArgumentTransposition, targetFqn,
                TrulicExpressionFormatter.Format(call), TrulicExpressionFormatter.Format(swapped));
        }
    }

    private static (ModuleDecl Module, FunctionDecl Function)? FunctionNamed(Context ctx, string module, string name) =>
        ctx.AllModules
            .Where(m => string.Equals(m.Name, module, StringComparison.Ordinal))
            .SelectMany(m => m.Declarations.OfType<FunctionDecl>().Select(fn => (Module: m, Function: fn)))
            .Where(c => string.Equals(c.Function.Name, name, StringComparison.Ordinal))
            .Select(c => ((ModuleDecl, FunctionDecl)?)c)
            .FirstOrDefault();

    /// <summary>
    /// For each adjacent pair of parameters declared with the same type, make
    /// the body read each in the other's place: every name the binder resolved
    /// to one of the two is renamed to the other. The checks keep their reads,
    /// so the variant is the body called with the two arguments swapped.
    /// <para>
    /// A pair declines when the body binds either name again (a <c>let</c>, a
    /// lambda parameter, a match binding): the renamed read would land in
    /// that binder. It also declines when the body reads the pair
    /// symmetrically, because the swap then computes the same value.
    /// </para>
    /// </summary>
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

            ModuleDecl? rewritten = ctx.Module;
            foreach (var read in reads)
            {
                var other = string.Equals(read.Name, first.Name, StringComparison.Ordinal) ? second.Name : first.Name;
                rewritten = rewritten is null ? null : MutationRewriter.ReplaceInModule(rewritten, read, read with { Name = other });
            }
            if (rewritten is null) continue;

            var type = first.Type.Format();
            ctx.Results.Add(new MutationVariant(
                rewritten, $"{ctx.Module.Name}.{function.Name}", MutationOp.ParameterTransposition,
                first.Location, second.End ?? second.Location,
                $"({first.Name}: {type}, {second.Name}: {type})",
                $"({second.Name}: {type}, {first.Name}: {type})",
                ctx.SubjectKind));
        }
    }

    /// <summary>Whether the body binds <paramref name="first"/> or
    /// <paramref name="second"/> again anywhere under it.</summary>
    private static bool Shadows(ModuleAnalysis analysis, Block body, string first, string second)
    {
        var binders = BoundSites.BindersUnder(
            body, new Dictionary<string, string>(StringComparer.Ordinal), analysis);
        return binders.Contains(first) || binders.Contains(second);
    }

    /// <summary>What a call runs: the callee's body, and its checks with the
    /// rejections they name.</summary>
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

    /// <summary>
    /// Whether <paramref name="logic"/> reads the two parameters symmetrically:
    /// with every read of one renamed to the other, it is the same program, up
    /// to the order of the operands of <c>==</c>, <c>!=</c>, the receiver and
    /// argument of <c>equalsIgnoringCase</c>, and of <c>+</c> and <c>*</c> over
    /// numbers, when the operands call nothing. A variant that
    /// swaps the two is then the original, so no row could ever tell it apart.
    /// The caller rules out a body that binds either name again.
    /// </summary>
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
            // Equality of two uppercase mappings is symmetric by its
            // definition (§3.1.2), as `==` is.
            CallExpr { Target: MemberAccessExpr { MemberName: "equalsIgnoringCase" } member, Arguments: [var other] }
                when CallsNothing(member.Object) && CallsNothing(other) =>
                $"Commuted.equalsIgnoringCase[{string.Join(",", new[] { form(member.Object), form(other) }.OrderBy(f => f, StringComparer.Ordinal))}]",
            _ => null,
        })));

        return string.Equals(Form(swap: false), Form(swap: true), StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether the two operands of <paramref name="binary"/> may trade places.
    /// An operand that calls a function does not: the calls run in order and
    /// the first rejection or failure wins, so <c>Risky(a) + Risky(b)</c>
    /// rejects with <c>a</c>'s payload where the swap rejects with
    /// <c>b</c>'s.
    /// </summary>
    private static bool Commutes(ModuleAnalysis analysis, BinaryExpr binary) => binary.Operator switch
    {
        "==" or "!=" => CallsNothing(binary),
        "+" or "*" => analysis.Typed.TypeOf(binary)?.Type.Format() is "Integer" or "Decimal" or "Rational" && CallsNothing(binary),
        _ => false,
    };

    private static bool CallsNothing(AstNode node) =>
        node is not CallExpr && AstWalk.Children(node).All(CallsNothing);

    private static void CollectParameterReads(
        ModuleAnalysis analysis, AstNode node, string first, string second, List<IdentifierExpr> reads)
    {
        if (node is IdentifierExpr id
            && analysis.Typed.SymbolOf(id) is Symbol.Parameter { Name: var name }
            && (string.Equals(name, first, StringComparison.Ordinal) || string.Equals(name, second, StringComparison.Ordinal)))
        {
            reads.Add(id);
        }
        foreach (var child in AstWalk.Children(node))
            CollectParameterReads(analysis, child, first, second, reads);
    }

    // ---- Rejection-kind substitution ------------------------------------------

    /// <summary>
    /// Substitute the rejection kind written at a rejection position
    /// (<c>rejects &lt;error&gt;</c> payload of a check, or a body
    /// <c>reject</c> statement) with each SIBLING variant of the same declared
    /// error union that carries an identical payload signature — so the edit
    /// is type-valid with the original arguments kept, and stays inside the
    /// declared closed set. Everything is resolved through binder facts
    /// (<see cref="VariantDomains"/>, the site scope, <see cref="BoundNames"/>):
    /// a spelling that could equally be a member path or a call to a visible
    /// function declines, never guesses from segment shape.
    /// </summary>
    private static void AddRejectionSwaps(
        Context ctx, AstNode error, IReadOnlyDictionary<string, string> scope, string targetFqn)
    {
        var reference = ResolveVariantReference(ctx, error, scope);
        if (reference is not { } r) return;

        foreach (var candidate in r.Domain.EffectiveVariants)
        {
            if (string.Equals(candidate.Name, r.VariantName, StringComparison.Ordinal)) continue;
            // Only an author-DECLARED variant is substitutable: the effective
            // set also carries compiler-injected variants (`Unexpected`)
            // that no author-written rejection may name, so an
            // edit to one could not have been written in source.
            if (!r.DeclaredNames.Contains(candidate.Name)) continue;
            if (!PayloadSignaturesMatch(r.Payload, candidate.Fields, r.Shape)) continue;

            var replacement = RenameVariant(error, candidate.Name);
            if (replacement is null) continue;
            Emit(ctx, error, replacement, MutationOp.RejectionKindSwap, targetFqn,
                TrulicExpressionFormatter.Format(error), TrulicExpressionFormatter.Format(replacement));
        }
    }

    /// <summary>How a variant reference spells its payload, which decides what
    /// "identical signature" means for a substitution candidate.</summary>
    private enum ReferenceShape
    {
        /// <summary>Bare or qualified name, no payload: candidates must be
        /// zero-payload.</summary>
        ValueOnly,
        /// <summary>Positional construction <c>Variant(a, b)</c>: candidates
        /// must declare the same ordered payload types.</summary>
        Positional,
        /// <summary>Named-record construction <c>Union.Variant { F: v }</c>:
        /// candidates must declare the same (name, type) field set.</summary>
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

    /// <summary>
    /// Positively resolve a written expression as a reference to a union /
    /// error variant, or decline (null). The dangerous shapes are all handled
    /// by declining: a dotted name whose head is a value (a member path), a
    /// module-prefixed spelling (whose owner segment would re-resolve in the
    /// wrong scope), an ambiguous owner or bare variant name, and a bare call
    /// that could name a visible function.
    /// </summary>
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
                ownerName = ExpressionTypes.PatternUnionOwner(q, ctx.Analysis);
                variantName = q.Parts[q.Parts.Count - 1];
                shape = ReferenceShape.ValueOnly;
                break;
            case IdentifierExpr id when !ExpressionTypes.IsWildcard(id):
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
                ownerName = ExpressionTypes.PatternUnionOwner(call, ctx.Analysis);
                variantName = qt.Parts[qt.Parts.Count - 1];
                shape = ReferenceShape.Positional;
                break;
            case ConstructExpr ctor:
            {
                var parts = ctor.Type.Name.Split('.');
                if (parts.Length < 2) return null; // a bare construction names a shape, not a variant
                head = parts[0];
                ownerName = ExpressionTypes.PatternUnionOwner(ctor, ctx.Analysis);
                variantName = parts[parts.Length - 1];
                shape = ReferenceShape.Named;
                break;
            }
            default:
                return null;
        }

        // A module-prefixed spelling (`Lib.Errors.E.Kind`) re-resolves its
        // owner segment in THIS module's scope, which may be a different
        // declaration from the one the author spelled — decline.
        if (ExpressionTypes.PatternOwnerPrefix(node, ctx.Analysis) is not null) return null;

        // A dotted name is a member path exactly when its head is a value, and
        // a bare name may BE a value or a visible function call — decline on
        // any collision rather than re-bind the reference.
        if (scope.ContainsKey(head)) return null;
        if (ctx.BoundNames.Contains(head)) return null;
        if (ownerName is null && ctx.VisibleFunctionNames.Contains(variantName)) return null;

        VariantDomain? domain;
        if (ownerName is not null)
        {
            // First-wins would silently pick between same-named owners from
            // different modules; require the owner name to be unambiguous.
            domain = SingleDomainNamed(ctx, ownerName);
            if (domain is null || !domain.Declares(variantName)) return null;
        }
        else
        {
            // A bare variant name resolves only when exactly one visible
            // domain declares it (the same poison-on-conflict rule the
            // payload indices apply).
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
        // An alias's own rejections are a domain too (#751): `reject
        // OutOfRange;` swaps within the alias's rejection set.
        var (caseDomains, caseRejections) = ctx.Domains.CaseCandidates(variantName);
        foreach (var domain in caseDomains.Concat(caseRejections))
        {
            if (found is not null) return null; // ambiguous — decline
            found = domain;
        }
        return found;
    }

    /// <summary>
    /// The variant names the owning union / error DECLARES in source, read
    /// from the declaring module's raw AST. Mutation writes author-level
    /// edits, so the author-facing population is the right one here (the
    /// same carve-out the doc emitters use): the EFFECTIVE set additionally
    /// carries compiler-injected variants no source rejection may name.
    /// Null (decline) when the declaring module cannot be identified.
    /// </summary>
    /// <remarks>
    /// A union's names are its inline cases only (<c>u.Variants</c>). A type
    /// case (#1241) is a value only with the value it holds, so it is no state
    /// a step or a swap can write bare, and leaving it out keeps every such
    /// mutant compilable (MutationMatchArmTests.AUnionThatListsTypes_…).
    /// </remarks>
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
                // A type's own rejections: an alias's, a shape's or an
                // entity's (#751).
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

    /// <summary>The reference with only its variant NAME segment renamed, or
    /// null for a shape the resolver never produces.</summary>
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

    /// <summary>
    /// The arrow operators of a transitions block: step each arrow's target to
    /// the next declared zero-payload state, drop and negate each guard, and
    /// swap each arrow with the next arrow that shares a source with it. A
    /// plain arrow (<see cref="TransitionChains.IsPlain"/>) outside a guarded
    /// chain keeps its target, and two plain arrows are not swapped. These
    /// edit the arrow structure rather than an expression, so they walk the
    /// block itself, not a code root. The target step resolves the target
    /// against the block's own state union (the union itself, or the type of
    /// the <c>on</c> field) and declines when that union cannot be named.
    /// </summary>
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

        // The entries whose arrows form a guarded chain: a transition with a
        // guard or an `otherwise`, and every member of a fact whose variant
        // has a guard on any arrow.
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
                // A plain arrow outside a guarded chain owes no row: its
                // target is the spec itself, and stepping it writes a
                // different machine, not a fault in this one. An arm of a
                // guarded chain owes a row ending in its target, which the
                // step tests.
                if (domain is not null && arrow.TargetVariant is { } target
                    && (chained.Contains(entry) || !TransitionChains.IsPlain(arrow)))
                    AddArrowTargetSwap(ctx, domain, arrow, target, targetFqn);

                if (arrow.Guard is { } guard)
                {
                    var written = TrulicExpressionFormatter.Format(guard);
                    Emit(ctx, arrow, arrow with { Guard = null }, MutationOp.ArrowGuardEdit, targetFqn,
                        ArrowText(arrow), ArrowText(arrow with { Guard = null }),
                        guard.Location, guard.End);
                    var negated = new UnaryExpr("!", guard, guard.Location);
                    Emit(ctx, guard, negated, MutationOp.ArrowGuardEdit, targetFqn,
                        $"when {written}", $"when {TrulicExpressionFormatter.Format(negated)}");
                }

                for (var j = i + 1; j < entry.Arrows.Count; j++)
                {
                    if (!ShareASource(entry.Arrows[j], arrow))
                        continue;
                    // Two plain arrows that share a source: the swap leaves
                    // the second never taken from that source, which the
                    // compiler reports (TRULIC2049), so it tests no row.
                    if (TransitionChains.IsPlain(arrow) && TransitionChains.IsPlain(entry.Arrows[j]))
                        break;
                    var arrows = new List<TransitionArrow>(entry.Arrows);
                    (arrows[i], arrows[j]) = (arrows[j], arrows[i]);
                    Emit(ctx, entry, entry with { Arrows = arrows }, MutationOp.ArrowReorder, targetFqn,
                        $"{ArrowText(arrow)}; {ArrowText(entry.Arrows[j])}",
                        $"{ArrowText(entry.Arrows[j])}; {ArrowText(arrow)}",
                        arrow.Location, entry.Arrows[j].End);
                    break;
                }
            }
        }
    }

    /// <summary>Whether two arrows can both leave one state: a fact's
    /// <c>_</c> (#744) leaves every state.</summary>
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
            IdentifierExpr id when !ExpressionTypes.IsWildcard(id) => id.Name,
            QualifiedIdentifierExpr q when q.Parts.Count == 2
                && string.Equals(q.Parts[0], domain.Name, StringComparison.Ordinal) => q.Parts[1],
            _ => null,
        };
        if (variantName is null || domain.PayloadOf(variantName) is not { Count: 0 }) return;
        var declared = DeclaredVariantNames(ctx, domain);
        if (declared is null) return;

        // The next declared zero-payload state, cyclically: the same step a
        // table cell or a match arm result takes.
        var order = new List<string>();
        foreach (var v in domain.EffectiveVariants)
            if (v.Fields.Count == 0 && declared.Contains(v.Name))
                order.Add(v.Name);
        var index = order.IndexOf(variantName);
        if (index < 0 || order.Count < 2) return;
        var replacement = RenameVariant(target, order[(index + 1) % order.Count]);
        if (replacement is null) return;
        Emit(ctx, target, replacement, MutationOp.ArrowTargetSwap, targetFqn,
            ArrowText(arrow), ArrowText(arrow with { TargetVariant = replacement }));
    }

    /// <summary>An arrow as a report shows it: <c>A, B => C when g</c>.</summary>
    private static string ArrowText(TransitionArrow arrow)
    {
        var sources = string.Join(", ", TransitionChains.SourcesOf(arrow));
        // An arrow that names no state keeps it, setting what its `with`
        // sets: a whole record's arrows (#744) are all of this form, and
        // `unchanged` would name two different arrows alike.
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
        Context ctx, AstNode target, AstNode replacement, MutationOp op, string targetFqn,
        string original, string replacementText, string? removedOperand = null,
        string? removedConnective = null) =>
        Emit(ctx, target, replacement, op, targetFqn, original, replacementText, target.Location, target.End,
            removedOperand, removedConnective);

    /// <summary>Emit an edit whose span is not the replaced node's own: an
    /// arrow edit replaces the arrow or the entry that holds the edited
    /// part.</summary>
    private static void Emit(
        Context ctx, AstNode target, AstNode replacement, MutationOp op, string targetFqn,
        string original, string replacementText, SourceLocation location, SourceLocation? end,
        string? removedOperand = null, string? removedConnective = null)
    {
        var rewritten = MutationRewriter.ReplaceInModule(ctx.Module, target, replacement);
        // A decorating block's clause stands on every arrow of its
        // transition: the edit lands on each copy.
        if (ctx.Copies.TryGetValue(target, out var copies))
            foreach (var copy in copies)
                rewritten = rewritten is null ? null : MutationRewriter.ReplaceInModule(rewritten, copy, AstClone.Deep(replacement));
        if (rewritten is null) return; // not in an executable position — decline
        ctx.Results.Add(new MutationVariant(
            rewritten, targetFqn, op, location, end, original, replacementText,
            ctx.SubjectKind, removedOperand, removedConnective));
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

        /// <summary>The current root's variant references another operator
        /// owns (<see cref="ClaimedValues"/>).</summary>
        public HashSet<AstNode> Claimed { get; set; } = new(ByReference.Instance);

        /// <summary>The copies of the current declaration's decorating clauses (<see cref="ClauseCopies"/>).</summary>
        public Dictionary<AstNode, List<AstNode>> Copies { get; set; } = new(ByReference.Instance);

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

        /// <summary>The analysis that typed <paramref name="module"/>'s nodes:
        /// this module's own, or an imported module's, built once.</summary>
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

        /// <summary>Every variant name a visible union declares: the bare
        /// names a value step considers.</summary>
        public HashSet<string> VariantNames { get; } = new(StringComparer.Ordinal);
        public List<MutationVariant> Results { get; } = new();
    }
}
