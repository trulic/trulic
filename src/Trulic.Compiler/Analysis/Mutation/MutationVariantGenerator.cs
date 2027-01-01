using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis.Mutation;

internal static class MutationVariantGenerator
{
    public static IReadOnlyList<MutationVariant> Generate(ParsedModule module) =>
        Generate(module, [module]);

    /// <summary>The variants of the one module of <paramref name="source"/>, written as edits of its text.</summary>
    public static IReadOnlyList<MutationVariant> Generate(SourceModule source) =>
        Generate(source.Module, [source.Module], source);

    /// <summary>The variants of <paramref name="module"/>. With <paramref name="source"/>, the text the module was
    /// parsed from, each variant is an edit of that text (<see cref="MutationTextEdit"/>) and parses its module when
    /// read. Without it, each variant names its mutation and has no module (<see cref="MutationVariant.Unwritten"/>),
    /// for a reader that needs only the identities, such as the editor placing a survivor.</summary>
    public static IReadOnlyList<MutationVariant> Generate(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules, SourceModule? source = null, BoundModule? prebound = null,
        Func<string, bool>? targetFilter = null)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));

        var boundModule = prebound ?? HirBinder.Bind(module, allModules);
        var analysis = boundModule.Analysis;
        var builtOver = analysis.BuiltOver;
        var moduleLookup = ModuleVisibility.BuildModuleLookup(builtOver);
        var ctx = new Context(
            boundModule,
            builtOver,
            analysis,
            VariantDomains.BuildIndex(analysis.Module, builtOver, moduleLookup),
            BoundNames.OfModule(analysis.Module, builtOver),
            VisibleFunctionNames(boundModule, builtOver),
            source is null ? null : Written(boundModule, source));

        foreach (var declaration in boundModule.Declarations)
        {
            if (targetFilter is not null
                && declaration is BoundFunctionDecl or BoundTypeAliasDecl
                && declaration.Name is { Length: > 0 } declName
                && !targetFilter(boundModule.Name + "." + declName))
                continue;
            ctx.Declaration = declaration;
            ctx.SubjectKind = SubjectKindOf(declaration);
            ctx.LocalNames = LocalNamesOf(declaration);

            foreach (var root in EnumerateRoots(ctx, declaration))
            {
                ctx.Part = root.Part;
                var rootNode = HirBinder.Unwrap(root.Node);
                List<BoundBinary> checkOperandDropSites = [];
                if (root.Kind == CodeRootKind.CheckCondition)
                {
                    AddSoleCheckDrop(ctx, rootNode, root.TargetFqn);
                    checkOperandDropSites = CheckOperandDropSites(rootNode);
                }
                if (root.Kind == CodeRootKind.RejectionPayload
                    && !DefinesAliasRejection(declaration, rootNode))
                {
                    AddRejectionSwaps(ctx, rootNode, boundModule.ScopeAt(rootNode), root.TargetFqn);
                }

                var sites = CollectSites(ctx, rootNode);
                if (sites.Count == 0)
                {
                    AddCheckOperandDrops(ctx, checkOperandDropSites, root.TargetFqn);
                    continue;
                }

                ctx.Claimed = ClaimedValues(ctx, sites, rootNode, root.Kind);
                foreach (var site in sites)
                {
                    AddSiteVariants(ctx, site, root.TargetFqn);
                    if (site is BoundBinary binary && ContainsBinary(checkOperandDropSites, binary))
                        AddCheckOperandDrops(ctx, binary, root.TargetFqn);
                }
            }

            if (declaration is BoundFunctionDecl function)
            {
                ctx.Part = function.Body is null ? null : new MutationEditedPart.Body();
                AddParameterTranspositions(ctx, function);
            }
            AddDeclarationCheckReorders(ctx, declaration);
            ctx.Part = null;
            AddArrowEdits(ctx, declaration);
        }

        return ctx.Results;
    }

    // The text of `module`. A text parsed apart from the module shares no node with it, so no site would find its
    // text and every variant would be lost; that is the caller's mistake, and it fails here.
    private static MutationSource Written(BoundModule module, SourceModule source)
    {
        var written = new MutationSource(source);
        return written.Holds(module)
            ? written
            : throw new ArgumentException(
                $"The text given for module '{module.Name}' is not the parse the module came from.", nameof(source));
    }

    // The parameters of a function and the names its body binds: the names that read as a value in the place of a
    // receiver. Elsewhere no name is known to, so a name moved there goes in parentheses.
    private static HashSet<string> LocalNamesOf(BoundDecl declaration)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (declaration is not BoundFunctionDecl function)
            return names;
        foreach (var parameter in function.Parameters)
            names.Add(parameter.Name);
        if (function.Body is { } body)
            CollectBinders(body, names);
        return names;
    }

    private static void CollectBinders(BoundNode root, HashSet<string> names)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            switch (node)
            {
                case BoundLet let:
                    names.Add(let.Name);
                    break;
                case BoundLambda lambda:
                    names.UnionWith(lambda.ParameterNames);
                    break;
                case BoundBinderPattern binder:
                    names.Add(binder.Name);
                    break;
                case BoundPattern pattern when !pattern.Binders.IsEmpty:
                    foreach (var id in pattern.Binders)
                        names.Add(id.Name);
                    break;
            }
        }
    }

    private static bool PlainName(Context ctx, BoundExpr node) =>
        HirBinder.Unwrap(node) is BoundReference { Name: var name } reference
        && reference is not BoundFieldReference { WrittenWithSelf: true }
        && ctx.LocalNames.Contains(name);

    // ---- Code-root enumeration on Typed HIR -----------------------------------

    private readonly record struct MutationRoot(
        BoundExpr Node, CodeRootKind Kind, string TargetFqn, MutationEditedPart? Part);

    private static List<MutationRoot> EnumerateRoots(Context ctx, BoundDecl declaration)
    {
        var roots = new List<MutationRoot>();
        switch (declaration)
        {
            case BoundFunctionDecl fn:
            {
                var target = $"{ctx.ModuleName}.{fn.Name}";
                if (fn.Body is { } body)
                    roots.Add(new MutationRoot(body, CodeRootKind.FunctionBody, target, new MutationEditedPart.Body()));
                AddCheckRoots(roots, fn.Checks, target);
                break;
            }
            case BoundRecordDecl record:
            {
                var target = $"{ctx.ModuleName}.{record.Name}";
                AddCheckRoots(roots, record.Checks, target);
                if (record.Transitions is { } transitions)
                    AddTransitionRoots(roots, transitions, target);
                break;
            }
            case BoundUnionDecl { Transitions: { } transitions } union:
                AddTransitionRoots(roots, transitions, $"{ctx.ModuleName}.{union.Name}");
                break;
            case BoundTypeAliasDecl alias:
                AddCheckRoots(roots, alias.Checks, $"{ctx.ModuleName}.{alias.Name}");
                break;
        }
        return roots;
    }

    private static void AddCheckRoots(
        List<MutationRoot> roots, ImmutableArray<BoundCheck> checks, string target)
    {
        for (var i = 0; i < checks.Length; i++)
        {
            var part = new MutationEditedPart.Check(i);
            roots.Add(new MutationRoot(checks[i].Condition, CodeRootKind.CheckCondition, target, part));
            roots.Add(new MutationRoot(checks[i].Rejects, CodeRootKind.RejectionPayload, target, part));
        }
    }

    private static void AddTransitionRoots(
        List<MutationRoot> roots, BoundTransitions transitions, string target)
    {
        if (transitions.InitRecord is { } initRecord)
        {
            foreach (var init in initRecord)
                roots.Add(new MutationRoot(init.Value, CodeRootKind.TransitionInit, target, null));
        }

        if (transitions.Decorating)
        {
            var seenClauses = new HashSet<BoundNode>(SameSyntax.Instance);
            foreach (var lent in transitions.Lent)
            {
                if (!lent.Moves || lent.Clauses is not { ClauseCopy: false } clauses || !seenClauses.Add(clauses))
                    continue;
                foreach (var check in clauses.Checks)
                {
                    roots.Add(new MutationRoot(check.Condition, CodeRootKind.CheckCondition, target, null));
                    roots.Add(new MutationRoot(check.Rejects, CodeRootKind.RejectionPayload, target, null));
                }
                foreach (var value in clauses.Events)
                    roots.Add(new MutationRoot(value, CodeRootKind.TransitionEvent, target, null));
                foreach (var update in clauses.Updates)
                    roots.Add(new MutationRoot(update.Value, CodeRootKind.TransitionWithUpdate, target, null));
            }
        }
        else
        {
            foreach (var entry in transitions.Entries)
                AddEntryRoots(roots, entry, target);
        }

        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                AddEntryRoots(roots, fact, target);
    }

    private static void AddEntryRoots(
        List<MutationRoot> roots, BoundTransitionEntry entry, string target)
    {
        foreach (var arrow in entry.Arrows)
        {
            if (arrow.Guard is { } guard)
                roots.Add(new MutationRoot(guard, CodeRootKind.TransitionGuard, target, null));
            var skipClauses = arrow.Inherited && arrow.ClauseCopy;
            if (!skipClauses)
            {
                foreach (var check in arrow.Checks)
                {
                    roots.Add(new MutationRoot(check.Condition, CodeRootKind.CheckCondition, target, null));
                    roots.Add(new MutationRoot(check.Rejects, CodeRootKind.RejectionPayload, target, null));
                }
            }
            if (!arrow.Inherited && arrow.Target is { } arrowTarget)
                roots.Add(new MutationRoot(arrowTarget, CodeRootKind.TransitionTarget, target, null));
            if (!skipClauses)
            {
                foreach (var value in arrow.Events)
                    roots.Add(new MutationRoot(value, CodeRootKind.TransitionEvent, target, null));
                foreach (var update in arrow.Updates)
                    roots.Add(new MutationRoot(update.Value, CodeRootKind.TransitionWithUpdate, target, null));
            }
        }
        if (entry.OtherwiseRejects is { } otherwise)
            roots.Add(new MutationRoot(otherwise, CodeRootKind.RejectionPayload, target, null));
    }

    // ---- Site collection & claiming on Typed HIR ------------------------------

    private static List<BoundNode> CollectSites(Context ctx, BoundExpr root)
    {
        var sites = new List<BoundNode>();
        Visit(root);
        return sites;

        void Visit(BoundNode node)
        {
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);

            if (IsCandidate(ctx, node))
                sites.Add(node);

            switch (node)
            {
                case BoundBlock block:
                    foreach (var stmt in block.Statements)
                        Visit(stmt);
                    if (block.Result is { } result)
                        Visit(result);
                    break;
                case BoundLet let:
                    Visit(let.Value);
                    break;
                case BoundReturn ret:
                    Visit(ret.Value);
                    break;
                case BoundReject reject:
                    Visit(reject.Error);
                    break;
                case BoundEmit emit:
                    Visit(emit.Event);
                    break;
                case BoundIf ifStmt:
                    Visit(ifStmt.Condition);
                    Visit(ifStmt.Then);
                    if (ifStmt.Else is { } elseBlock)
                    {
                        if (elseBlock.Synthesized)
                            ctx.ElseIfOwners[elseBlock] = ifStmt;
                        Visit(elseBlock);
                    }
                    break;
                case BoundExpressionStatement exprStmt:
                    Visit(exprStmt.Expression);
                    break;
                case BoundBinary binary:
                    Visit(binary.Left);
                    Visit(binary.Right);
                    break;
                case BoundUnary unary:
                    Visit(unary.Operand);
                    break;
                case BoundCall call:
                    if (call.DottedTarget is null)
                    {
                        var callee = HirBinder.Unwrap(call.Callee);
                        if (callee is BoundMemberAccess member)
                            Visit(member.Object);
                        else if (callee is not BoundFieldReference { WrittenWithSelf: true })
                            Visit(callee);
                    }
                    foreach (var arg in call.Arguments)
                        Visit(arg);
                    break;
                case BoundMemberAccess member:
                    Visit(member.Object);
                    break;
                case BoundIndex index:
                    Visit(index.Collection);
                    Visit(index.Index);
                    break;
                case BoundFieldInit field:
                    if (field.Key is { } key)
                        Visit(key);
                    Visit(field.Value);
                    break;
                case BoundIndexedFieldUpdate update:
                    foreach (var seg in update.Segments)
                        if (seg.Index is { } segIndex)
                            Visit(segIndex);
                    Visit(update.Value);
                    break;
                case BoundWith with:
                    Visit(with.Base);
                    foreach (var update in with.Updates)
                        Visit(update);
                    break;
                case BoundMatch match:
                    Visit(match.Subject);
                    foreach (var arm in match.Arms)
                    {
                        foreach (var comparison in HirWalk.DescendantsAndSelf(arm.Pattern).OfType<BoundComparisonPattern>())
                            Visit(comparison);
                        if (arm.Guard is { } guard)
                            Visit(guard);
                        Visit(arm.Body);
                    }
                    break;
                case BoundTable table:
                    foreach (var input in table.Inputs)
                        Visit(input);
                    foreach (var row in table.Rows)
                    {
                        foreach (var pattern in row.Patterns)
                            Visit(pattern);
                        Visit(row.Result);
                    }
                    break;
                case BoundRecord record:
                    foreach (var field in record.Fields)
                        Visit(field);
                    break;
                case BoundMap map:
                    foreach (var entry in map.Entries)
                        Visit(entry);
                    break;
                case BoundSome some:
                    Visit(some.Value);
                    break;
                case BoundConditional conditional:
                    Visit(conditional.Condition);
                    Visit(conditional.Then);
                    Visit(conditional.Else);
                    break;
                case BoundSet set:
                    foreach (var element in set.Elements)
                        Visit(element);
                    break;
                case BoundList list:
                    foreach (var element in list.Elements)
                        Visit(element);
                    break;
                case BoundLambda lambda:
                    Visit(lambda.Body);
                    break;
                case BoundRounded rounded:
                    Visit(rounded.Operand);
                    if (rounded.Increment is { } increment)
                        Visit(increment);
                    break;
                case BoundErrorExpr error:
                    foreach (var child in error.Children)
                        Visit(child);
                    break;
                case BoundComparisonPattern comparison:
                    Visit(comparison.Operand);
                    break;
                case BoundAsPattern asPat:
                    Visit(asPat.Inner);
                    break;
                case BoundSomePattern somePat:
                    Visit(somePat.Value);
                    break;
                case BoundVariantPattern variantPat:
                    foreach (var payload in variantPat.Payload)
                        Visit(payload);
                    break;
                case BoundRecordPattern recordPat:
                    foreach (var field in recordPat.Fields)
                        Visit(field.Pattern);
                    break;
                case BoundLiteralPattern litPat:
                    Visit(litPat.Value);
                    break;
                case BoundValuePattern valPat:
                    Visit(valPat.Value);
                    break;
            }
        }
    }

    private static bool IsCandidate(Context ctx, BoundNode node) => node switch
    {
        BoundBinary or BoundUnary or BoundRounded or BoundTable or BoundMatch
            or BoundReject or BoundRecord or BoundConditional or BoundComparisonPattern or BoundWith => true,
        BoundBlock { Form: BoundBlockForm.Block } => true,
        BoundIf { Else: not null } => true,
        BoundLiteral { Kind: LiteralKind.Boolean } => true,
        BoundMemberAccess => true,
        BoundPath { Parts.Length: >= 2 } => true,
        BoundCall call => IsCandidateCall(call),
        BoundFieldReference { WrittenWithSelf: true } => false,
        BoundReference reference => ctx.VariantNames.Contains(reference.Name),
        _ => false,
    };

    private static bool IsCandidateCall(BoundCall call)
    {
        if (call.DottedTarget is not null)
            return true;
        return HirBinder.Unwrap(call.Callee) switch
        {
            BoundFieldReference { WrittenWithSelf: true } => false,
            BoundMemberAccess or BoundPath { Parts.Length: >= 2 } or BoundReference => true,
            _ => false,
        };
    }

    private static HashSet<BoundNode> ClaimedValues(
        Context ctx, List<BoundNode> sites, BoundExpr root, CodeRootKind rootKind)
    {
        var claimed = new HashSet<BoundNode>(SameSyntax.Instance);
        if (rootKind is CodeRootKind.RejectionPayload or CodeRootKind.TransitionTarget)
            claimed.Add(root);
        if (rootKind is CodeRootKind.TransitionGuard or CodeRootKind.CheckCondition
            && root is BoundLiteral { Kind: LiteralKind.Boolean })
            claimed.Add(root);

        foreach (var desc in HirWalk.DescendantsAndSelf(root))
        {
            switch (desc)
            {
                case BoundSet { Elements.Length: >= 3 } set:
                    ClaimUnchangedSetSteps(ctx, set, claimed);
                    break;
                case BoundIf { Condition: var stmtCond }
                    when HirBinder.Unwrap(stmtCond) is BoundLiteral { Kind: LiteralKind.Boolean } stmtLit:
                    claimed.Add(stmtLit);
                    break;
                case BoundConditional { Condition: var exprCond }
                    when HirBinder.Unwrap(exprCond) is BoundLiteral { Kind: LiteralKind.Boolean } exprLit:
                    claimed.Add(exprLit);
                    break;
                case BoundMatch match:
                    foreach (var arm in match.Arms)
                        if (arm.Guard is { } guard
                            && HirBinder.Unwrap(guard) is BoundLiteral { Kind: LiteralKind.Boolean } guardLit)
                            claimed.Add(guardLit);
                    break;
            }
        }

        foreach (var site in sites)
        {
            switch (site)
            {
                case BoundTable table:
                    foreach (var row in table.Rows)
                    {
                        claimed.Add(HirBinder.Unwrap(row.Result));
                        foreach (var pattern in row.Patterns)
                            foreach (var desc in HirWalk.DescendantsAndSelf(pattern))
                                claimed.Add(desc is BoundExpr e ? HirBinder.Unwrap(e) : desc);
                    }
                    break;
                case BoundMatch match:
                    foreach (var arm in match.Arms)
                    {
                        var body = HirBinder.Unwrap(arm.Body);
                        claimed.Add(body is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }
                            ? HirBinder.Unwrap(expr)
                            : body);
                    }
                    break;
                case BoundReject reject:
                    claimed.Add(HirBinder.Unwrap(reject.Error));
                    break;
                case BoundCall call:
                    claimed.Add(HirBinder.Unwrap(call.Callee));
                    break;
                case BoundBinary binary:
                    if (HirBinder.Unwrap(binary.Left) is BoundLiteral { Kind: LiteralKind.Boolean } leftLit)
                        claimed.Add(leftLit);
                    if (HirBinder.Unwrap(binary.Right) is BoundLiteral { Kind: LiteralKind.Boolean } rightLit)
                        claimed.Add(rightLit);
                    break;
                case BoundUnary unary:
                    if (HirBinder.Unwrap(unary.Operand) is BoundLiteral { Kind: LiteralKind.Boolean } opLit)
                        claimed.Add(opLit);
                    break;
            }
        }
        return claimed;
    }

    private static bool ContainsBinary(List<BoundBinary> candidates, BoundBinary target)
    {
        for (var i = 0; i < candidates.Count; i++)
            if (ReferenceEquals(candidates[i].Syntax, target.Syntax))
                return true;
        return false;
    }

    private static void AddSiteVariants(Context ctx, BoundNode site, string targetFqn)
    {
        var scope = ctx.BoundModule.ScopeAt(site);
        switch (site)
        {
            case BoundBinary bin:
                AddBinaryOperatorSwap(ctx, bin, scope, targetFqn);
                break;
            case BoundComparisonPattern comparison:
                AddComparisonOperatorSwap(ctx, comparison, targetFqn);
                break;
            case BoundUnary una:
            {
                var operand = HirBinder.Unwrap(una.Operand);
                // A negative numeric literal is a literal, and no literal is edited.
                if (MutationFunctions.IsNegation(una.Operator)
                    || una.Operator == "-" && operand is not BoundLiteral)
                {
                    Emit(ctx, una, operand, MutationOp.NegationRemoval, targetFqn,
                        AstShape.Format(una),
                        AstShape.Format(operand),
                        edit: source => source.ReplaceWith(una, operand));
                }
                break;
            }
            case BoundRounded rounded:
                if (MutationOperatorSeam.Rewrite(MutationOp.RoundingModeFlip, rounded.Mode)
                    is { } flippedMode)
                {
                    Emit(ctx, rounded, rounded with { Syntax = Synthesis.NoSyntax, Synthesized = true, Mode = flippedMode },
                        MutationOp.RoundingModeFlip, targetFqn, rounded.Mode, flippedMode,
                        edit: source => source.RoundingMode(rounded, flippedMode));
                }
                AddRoundingDigitSteps(ctx, rounded, targetFqn);
                break;
            case BoundTable table:
                AddTableCellFlips(ctx, table, targetFqn);
                AddReorders(ctx, table, table.Rows, ctx.Regions.Rows(table), targetFqn,
                    row => string.Join(", ", row.Patterns.Select(AstShape.Format)) is var cells && row.Patterns.Length > 1 ? $"({cells})" : cells,
                    row => row.Result,
                    rows => table with { Syntax = Synthesis.NoSyntax, Synthesized = true, Rows = rows });
                break;
            case BoundMatch match:
                AddMatchArmResultSteps(ctx, match, targetFqn);
                AddArmGuardDeletions(ctx, match, targetFqn);
                AddReorders(ctx, match, match.Arms, ctx.Regions.Arms(match), targetFqn,
                    arm => AstShape.Format(arm.Pattern) + (arm.Guard is { } guard ? $" when {AstShape.Format(HirBinder.Unwrap(guard))}" : ""),
                    arm => arm.Body,
                    arms => match with { Syntax = Synthesis.NoSyntax, Synthesized = true, Arms = arms });
                break;
            case BoundWith with:
                AddUpdateEdits(ctx, with, with.Updates, targetFqn, (update, updates) => updates.IsEmpty
                    ? (HirBinder.Unwrap(with.Base), source => source.ReplaceWith(with, HirBinder.Unwrap(with.Base)))
                    : (with with { Syntax = Synthesis.NoSyntax, Synthesized = true, Updates = updates },
                        source => source.RemoveListed(update, with.Updates)));
                break;
            case BoundReject reject:
            {
                var error = HirBinder.Unwrap(reject.Error);
                AddRejectionSwaps(ctx, error, ctx.BoundModule.ScopeAt(error) ?? scope, targetFqn);
                break;
            }
            case BoundBlock block:
                AddIfGuardDeletions(ctx, block, targetFqn);
                AddEventEdits(ctx, block, block.Statements, targetFqn, statements =>
                    block with { Syntax = Synthesis.NoSyntax, Synthesized = true, Statements = statements });
                break;
            case BoundIf branch:
                AddConditionNegation(ctx, HirBinder.Unwrap(branch.Condition), targetFqn);
                break;
            case BoundConditional branch:
                AddConditionNegation(ctx, HirBinder.Unwrap(branch.Condition), targetFqn,
                    isTernary: branch.Syntax.Kind == SyntaxKind.TernaryExpression);
                break;
            case BoundLiteral literal:
                if (!ctx.Claimed.Contains(literal))
                    AddEnumerableValueStep(
                        ctx, literal, scope, targetFqn, MutationOp.VariantValueStep);
                break;
            case BoundMemberAccess or BoundPath or BoundCall or BoundReference or BoundRecord:
            {
                var expr = (BoundExpr)site;
                if (expr is BoundMemberAccess or BoundPath or BoundCall)
                    AddIntrinsicReplacement(ctx, expr, scope, targetFqn);
                if (expr is BoundCall call)
                    AddArgumentTranspositions(ctx, call, targetFqn);
                if (!ctx.Claimed.Contains(expr))
                    AddVariantStep(ctx, expr, scope, targetFqn, MutationOp.VariantValueStep);
                break;
            }
        }
    }

    // ---- Intrinsic replacements -----------------------------------------------

    private readonly record struct ResolvedIntrinsic(
        string MemberName,
        BoundExpr ReceiverExpr,
        BoundType ReceiverType,
        ImmutableArray<BoundExpr> Arguments,
        bool Called);

    private static ResolvedIntrinsic? ResolveIntrinsicTarget(
        Context ctx, BoundExpr node, BoundScope? scope)
    {
        var analysis = ctx.Analysis;
        if (node is BoundCall call)
        {
            var callee = HirBinder.Unwrap(call.Callee);
            if (call.DottedTarget is null && callee is BoundMemberAccess ma)
            {
                var receiverExpr = HirBinder.Unwrap(ma.Object);
                var receiverType = call.ReceiverType ?? MemberCallAnalyzer.ReadType(receiverExpr, scope, analysis);
                if (receiverType is null) return null;
                return new ResolvedIntrinsic(ma.Member, receiverExpr, receiverType, call.Arguments, Called: true);
            }
            if (call.WrittenCallPath is { Count: >= 2 } parts
                && call.View is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax dotted })
            {
                var memberName = parts[parts.Count - 1];
                var prefixCount = parts.Count - 1;
                var receiverType = IntrinsicReceivers.DottedReceiverOf(dotted, analysis)
                    ?? call.ReceiverType
                    ?? (callee is BoundMemberAccess dma ? dma.Object.Type : null)
                    ?? (callee is BoundPath { Symbol: BoundMemberSymbol { Owner: { } owner } } ? owner : null)
                    ?? ctx.BoundModule.PathPrefixTypeOf(dotted, prefixCount)
                    ?? MemberCallAnalyzer.FallbackReadPath(parts.Take(prefixCount).ToList(), dotted.Location, scope, analysis);
                if (receiverType is null) return null;
                var receiverExpr = SynthesizeDottedPrefix(parts, prefixCount, receiverType);
                return new ResolvedIntrinsic(memberName, receiverExpr, receiverType, call.Arguments, Called: true);
            }
            return null;
        }

        if (node is BoundMemberAccess access)
        {
            var receiverExpr = HirBinder.Unwrap(access.Object);
            var receiverType = MemberCallAnalyzer.ReadType(receiverExpr, scope, analysis);
            if (receiverType is null) return null;
            return new ResolvedIntrinsic(access.Member, receiverExpr, receiverType, ImmutableArray<BoundExpr>.Empty, Called: false);
        }

        if (node is BoundPath { Parts.Length: >= 2 } path
            && path.View is QualifiedNameExpressionSyntax dottedPath)
        {
            var memberName = path.Parts[path.Parts.Length - 1];
            var prefixCount = path.Parts.Length - 1;
            var receiverType = IntrinsicReceivers.DottedReceiverOf(dottedPath, analysis)
                ?? (path.Symbol is BoundMemberSymbol { Owner: { } owner } ? owner : null)
                ?? ctx.BoundModule.PathPrefixTypeOf(path, prefixCount)
                ?? MemberCallAnalyzer.FallbackReadPath(path.Parts.Take(prefixCount).ToList(), path.Location, scope, analysis);
            if (receiverType is null) return null;
            var receiverExpr = SynthesizeDottedPrefix(path.Parts, prefixCount, receiverType);
            return new ResolvedIntrinsic(memberName, receiverExpr, receiverType, ImmutableArray<BoundExpr>.Empty, Called: false);
        }

        return null;
    }

    private static BoundExpr SynthesizeDottedPrefix(
        IReadOnlyList<string> parts, int prefixCount, BoundType receiverType) =>
        prefixCount == 1
            ? new BoundUnresolvedReference(Synthesis.NoSyntax, receiverType, parts[0]) { Synthesized = true }
            : new BoundPath(Synthesis.NoSyntax, receiverType, [.. parts.Take(prefixCount)], null, null) { Synthesized = true };

    private static BoundCall DropFirst(BoundExpr receiver) =>
        new(Synthesis.NoSyntax, null,
            new BoundMemberAccess(Synthesis.NoSyntax, null, receiver, "drop", null) { Synthesized = true },
            [new BoundLiteral(Synthesis.NoSyntax, null, LiteralKind.Integer, "1") { Synthesized = true }],
            null, true, receiver.Type) { Synthesized = true };

    private static void AddIntrinsicReplacement(
        Context ctx, BoundExpr node, BoundScope? scope, string targetFqn)
    {
        if (ResolveIntrinsicTarget(ctx, node, scope) is not { } resolved)
            return;

        var analysis = ctx.Analysis;
        var named = IntrinsicCallSignatures.Named(resolved.MemberName);
        var collection = IntrinsicCallSignatures.CollectionOperation(resolved.MemberName);
        if (named.Count == 0 && collection is null) return;
        if (analysis.DeclaresMember(resolved.ReceiverType, resolved.MemberName)) return;

        var signature = named.FirstOrDefault(candidate => candidate.Arity == resolved.Arguments.Length);
        var resolvedReceiver = signature is null
            ? null
            : IntrinsicCallSignatures.ResolveReceiver(signature, resolved.ReceiverType, analysis);
        var resolvedCollection = collection is null
            ? null
            : IntrinsicCallSignatures.ResolveCollectionReceiver(collection, resolved.ReceiverType, analysis);

        if (collection is not null
            && resolvedCollection?.Element is { } element
            && IntrinsicCallSignatures.IsCollatedSort(resolved.MemberName, resolved.Arguments.Length)
            && node is BoundCall sortCall
            && HirBinder.Unwrap(sortCall.Arguments[0]) is BoundLambda selector
            && IntrinsicCallAnalyzer.LambdaResultType(selector, element, scope, ctx.BoundModule) is { } selectorResult
            && analysis.ResolveBaseType(selectorResult)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "String" }
            && HirBinder.Unwrap(sortCall.Arguments[1]) is BoundReference { WrittenName: "Collation" } capArg
            && MemberCallAnalyzer.ReadType(capArg, scope, analysis) is { } capability
            && analysis.ResolveBaseType(capability)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Collation" })
        {
            var targetText = AstShape.Format(HirBinder.Unwrap(sortCall.Callee));
            var selectorText = AstShape.Format(selector);
            Emit(
                ctx, sortCall,
                sortCall with { Syntax = Synthesis.NoSyntax, Synthesized = true, Arguments = [sortCall.Arguments[0]] },
                MutationOp.CollationCapabilityElision, targetFqn,
                $"{targetText}({selectorText}, {AstShape.Format(capArg)})",
                $"{targetText}({selectorText})",
                edit: source => source.ElideSecondArgument(HirBinder.Unwrap(sortCall.Arguments[0]), capArg));
            return;
        }

        var argumentTypes = new BoundType?[resolved.Arguments.Length];
        int aliasHops;
        IntrinsicMutationKind mutation;
        if (collection is not null && resolvedCollection is not null
            && (resolved.Called || collection.AllowsProperty)
            && IntrinsicCallSignatures.Accepts(collection, resolved.Arguments.Length)
            && IntrinsicCallSignatures.CollectionMutation(resolved.MemberName) is { } change)
        {
            if (resolved.MemberName == "concat" && resolved.Arguments is [var other]
                && HirBinder.Unwrap(other).View is { } view && ListBuilders.AlwaysEmpty(view))
                return;
            mutation = change;
            aliasHops = resolvedCollection.AliasHops;
        }
        else
        {
            if (signature is null || !(resolved.Called || signature.AllowsProperty) || resolvedReceiver is null)
                return;
            mutation = signature.MutationKind;
            aliasHops = resolvedReceiver.AliasHops;
            var slots = IntrinsicCallSignatures.ArgumentSlots(signature, resolvedReceiver, analysis);
            for (var i = 0; i < resolved.Arguments.Length; i++)
                argumentTypes[i] = MemberCallAnalyzer.ReadType(resolved.Arguments[i], scope, analysis);
            if (slots.Count != argumentTypes.Length)
                return;
            for (var i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                var value = argumentTypes[i];
                if (slot is null || value is null) return;
                var argNode = HirBinder.Unwrap(resolved.Arguments[i]);
                var argView = argNode.View;
                var conv = ConversionLattice.Spelling(
                        analysis.Facts.ConversionChecked(argNode.Syntax, value, slot)
                        ?? ConversionLattice.Between(value, slot, analysis), value, slot, analysis)
                    ?? (argView is not null && IntrinsicCallSignatures.ConstantSpellsSlot(argView, slot, analysis)
                        ? ConversionLattice.Spelling(Conversion.None.Instance, slot, slot, analysis)
                        : null);
                if (conv is null) return;
            }

        }

        var receiverExpr = resolved.ReceiverExpr;

        Func<MutationSource, IReadOnlyList<TextChange>?>? edit = mutation switch
        {
            IntrinsicMutationKind.ReplaceMember => source => source.Rename(node, signature!.MutationMember!),
            IntrinsicMutationKind.ReplaceWithReceiver => source => source.ReplaceWithReceiver(node, receiverExpr, aliasHops),
            IntrinsicMutationKind.ReverseResult => source => source.ReverseResult(node),
            IntrinsicMutationKind.ReverseReceiver => source => source.AppendToReceiver(node, receiverExpr, ".Reverse"),
            IntrinsicMutationKind.DropFirst => source => source.AppendToReceiver(node, receiverExpr, ".drop(1)"),
            IntrinsicMutationKind.ReplaceWithEquality
                when node is BoundCall { Arguments.Length: 1 } eqCall
                     && argumentTypes[0] is { } otherType
                     && analysis.ResolveBaseType(otherType) is { } otherBase =>
                source => source.ReplaceWithEquality(node, receiverExpr, aliasHops, HirBinder.Unwrap(eqCall.Arguments[0]), otherBase.AliasHops),
            _ => null,
        };
        BoundExpr? replacement = mutation switch
        {
            IntrinsicMutationKind.ReplaceMember => RenameMember(node, signature!.MutationMember!),
            IntrinsicMutationKind.ReplaceWithReceiver => UnwrapReceiver(receiverExpr, aliasHops),
            IntrinsicMutationKind.ReverseResult =>
                new BoundMemberAccess(Synthesis.NoSyntax, null, node, "Reverse", null) { Synthesized = true },
            IntrinsicMutationKind.ReverseReceiver or IntrinsicMutationKind.DropFirst
                when node is BoundCall joined && (receiverExpr.View is not { } receiverView || !ListBuilders.AlwaysEmpty(receiverView)) =>
                joined with
                {
                    Syntax = Synthesis.NoSyntax,
                    Synthesized = true,
                    Callee = new BoundMemberAccess(
                        Synthesis.NoSyntax, null,
                        mutation == IntrinsicMutationKind.DropFirst
                            ? DropFirst(receiverExpr)
                            : new BoundMemberAccess(Synthesis.NoSyntax, null, receiverExpr, "Reverse", null) { Synthesized = true },
                        resolved.MemberName, null)
                    {
                        Synthesized = true,
                    },
                },
            IntrinsicMutationKind.ReplaceWithEquality
                when node is BoundCall { Arguments.Length: 1 } eqCall
                     && argumentTypes[0] is { } otherType
                     && analysis.ResolveBaseType(otherType) is { } otherBase =>
                new BoundBinary(
                    Synthesis.NoSyntax, null,
                    UnwrapReceiver(receiverExpr, aliasHops), "==",
                    UnwrapReceiver(HirBinder.Unwrap(eqCall.Arguments[0]), otherBase.AliasHops))
                {
                    Synthesized = true,
                },
            _ => null,
        };
        if (replacement is not null && edit is not null)
        {
            Emit(
                ctx,
                node,
                replacement,
                MutationOp.IntrinsicCallReplacement,
                targetFqn,
                AstShape.Format(node),
                AstShape.Format(replacement),
                edit: edit);
        }

        if (signature?.Name is "mod" or "rem"
            && node is BoundCall { Arguments.Length: 1 } remainderCall)
        {
            var divisor = HirBinder.Unwrap(remainderCall.Arguments[0]);
            if (!string.Equals(
                    LogicHasher.HirStructureFormOf(resolved.ReceiverExpr),
                    LogicHasher.HirStructureFormOf(divisor),
                    StringComparison.Ordinal))
            {
                var transposed = remainderCall with
                {
                    Syntax = Synthesis.NoSyntax,
                    Synthesized = true,
                    Callee = new BoundMemberAccess(Synthesis.NoSyntax, null, divisor, resolved.MemberName, null) { Synthesized = true },
                    Arguments = [receiverExpr],
                };
                Emit(
                    ctx,
                    remainderCall,
                    transposed,
                    MutationOp.ArgumentTransposition,
                    targetFqn,
                    AstShape.Format(remainderCall),
                    AstShape.Format(transposed),
                    edit: source => source.SwapReceiverWithArgument(remainderCall, receiverExpr, divisor, PlainName(ctx, divisor)));
            }
        }
    }

    private static BoundExpr? RenameMember(BoundExpr node, string replacement)
    {
        switch (node)
        {
            case BoundMemberAccess member:
                if (member.WrittenPath is { Count: >= 2 } parts)
                    return new BoundPath(Synthesis.NoSyntax, null, [.. parts.Take(parts.Count - 1), replacement], null, null) { Synthesized = true };
                return new BoundMemberAccess(Synthesis.NoSyntax, null, HirBinder.Unwrap(member.Object), replacement, null) { Synthesized = true };
            case BoundPath { Parts.Length: >= 2 } path:
                return new BoundPath(Synthesis.NoSyntax, null, [.. path.Parts.Take(path.Parts.Length - 1), replacement], null, null) { Synthesized = true };
            case BoundCall call:
                if (call.WrittenCallPath is { Count: >= 2 } callParts)
                {
                    var renamedPath = new BoundPath(Synthesis.NoSyntax, null, [.. callParts.Take(callParts.Count - 1), replacement], null, null) { Synthesized = true };
                    return call with { Syntax = Synthesis.NoSyntax, Synthesized = true, Callee = renamedPath };
                }
                return RenameMember(HirBinder.Unwrap(call.Callee), replacement) is { } target
                    ? call with { Syntax = Synthesis.NoSyntax, Synthesized = true, Callee = target }
                    : null;
            default:
                return null;
        }
    }

    private static BoundExpr UnwrapReceiver(BoundExpr receiver, int aliasHops)
    {
        for (var i = 0; i < aliasHops; i++)
            receiver = new BoundMemberAccess(Synthesis.NoSyntax, null, receiver, "Value", null) { Synthesized = true };
        return receiver;
    }

    // ---- Operator swaps -------------------------------------------------------

    private static void AddSoleCheckDrop(Context ctx, BoundExpr condition, string targetFqn)
    {
        if (ContainsBooleanConnective(condition)
            || condition is BoundLiteral { Kind: LiteralKind.Boolean, Value: "true" })
            return;
        var original = AstShape.Format(condition);
        var literalTrue = new BoundLiteral(Synthesis.NoSyntax, null, LiteralKind.Boolean, "true") { Synthesized = true };
        Emit(ctx, condition, literalTrue,
            MutationOp.CheckOperandDrop, targetFqn, original, "true", removedOperand: original,
            edit: source => source.Replace(condition, "true"));
    }

    private static bool ContainsBooleanConnective(BoundNode root)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
            if (node is BoundBinary binary && MutationOperatorSeam.ClassifyBinaryOperator(binary.Operator) == MutationOp.BooleanConnectiveSwap)
                return true;
        return false;
    }

    private static List<BoundBinary> CheckOperandDropSites(BoundExpr condition)
    {
        var sites = new List<BoundBinary>();
        foreach (var node in HirWalk.DescendantsAndSelf(condition))
            if (node is BoundBinary binary && MutationOperatorSeam.ClassifyBinaryOperator(binary.Operator) == MutationOp.BooleanConnectiveSwap)
                sites.Add(binary);
        return sites;
    }

    private static void AddCheckOperandDrops(
        Context ctx, List<BoundBinary> sites, string targetFqn)
    {
        foreach (var site in sites)
            AddCheckOperandDrops(ctx, site, targetFqn);
    }

    private static void AddCheckOperandDrops(Context ctx, BoundBinary binary, string targetFqn)
    {
        if (MutationOperatorSeam.ClassifyBinaryOperator(binary.Operator) != MutationOp.BooleanConnectiveSwap) return;
        var leftNode = HirBinder.Unwrap(binary.Left);
        var rightNode = HirBinder.Unwrap(binary.Right);
        var original = AstShape.Format(binary);
        var left = OperandText(leftNode);
        var right = OperandText(rightNode);
        Emit(ctx, binary, rightNode, MutationOp.CheckOperandDrop, targetFqn,
            original, AstShape.Format(rightNode), removedOperand: $"{left} {binary.Operator}",
            removedConnective: binary.Operator, edit: source => source.ReplaceWith(binary, rightNode));
        Emit(ctx, binary, leftNode, MutationOp.CheckOperandDrop, targetFqn,
            original, AstShape.Format(leftNode), removedOperand: $"{binary.Operator} {right}",
            removedConnective: binary.Operator, edit: source => source.ReplaceWith(binary, leftNode));
    }

    private static string OperandText(BoundExpr operand) => operand is BoundBinary binary
        && MutationOperatorSeam.ClassifyBinaryOperator(binary.Operator) == MutationOp.BooleanConnectiveSwap
        ? $"({AstShape.Format(operand)})"
        : AstShape.Format(operand);

    private static void AddComparisonOperatorSwap(
        Context ctx, BoundComparisonPattern comparison, string targetFqn)
    {
        var op = MutationOperatorSeam.ClassifyBinaryOperator(comparison.Operator);
        if (op is null) return;
        if (MutationOperatorSeam.Rewrite(op.Value, comparison.Operator) is not { } replacement) return;
        Emit(ctx, comparison, comparison with { Syntax = Synthesis.NoSyntax, Synthesized = true, Operator = replacement },
            op.Value, targetFqn, comparison.Operator, replacement,
            edit: source => source.ComparisonOperator(comparison, replacement));
    }

    private static void AddBinaryOperatorSwap(
        Context ctx, BoundBinary bin, BoundScope? scope, string targetFqn)
    {
        var op = MutationOperatorSeam.ClassifyBinaryOperator(bin.Operator);
        if (op is null) return;

        if (MutationOperatorSeam.Rewrite(op.Value, bin.Operator) is not { } replacement) return;

        if (op == MutationOp.ArithmeticSwap)
        {
            var leftBase = BaseTypeOf(bin.Left, scope, ctx.Analysis);
            var rightBase = BaseTypeOf(bin.Right, scope, ctx.Analysis);
            if (!SwapKeepsTheType(bin.Operator, replacement, leftBase, rightBase))
            {
                if (MutationOperatorSeam.TypeKeepingFallback(op.Value, bin.Operator) is not { } fallback
                    || !SwapKeepsTheType(bin.Operator, fallback, leftBase, rightBase))
                    return;
                replacement = fallback;
            }
        }

        Emit(ctx, bin, bin with { Syntax = Synthesis.NoSyntax, Synthesized = true, Operator = replacement },
            op.Value, targetFqn, bin.Operator, replacement,
            edit: source => source.BinaryOperator(bin, replacement));
    }

    private static string? BaseTypeOf(BoundExpr operand, BoundScope? scope, ModuleAnalysis analysis)
    {
        var type = MemberCallAnalyzer.ReadType(operand, scope, analysis);
        if (type is not null && analysis.ResolveBaseType(type)?.Base is { } resolved)
            return resolved.Identity is BoundTypeIdentity.BuiltIn builtIn ? builtIn.Name : resolved.Name.Head;
        return null;
    }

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
        Context ctx, BoundTable table, string targetFqn)
    {
        foreach (var row in table.Rows)
        {
            var result = HirBinder.Unwrap(row.Result);
            AddEnumerableValueStep(ctx, result, ctx.BoundModule.ScopeAt(result), targetFqn, MutationOp.TableCellFlip);
        }
    }

    // ---- Match-arm result steps ------------------------------------------------

    private static void AddMatchArmResultSteps(
        Context ctx, BoundMatch match, string targetFqn)
    {
        foreach (var arm in match.Arms)
        {
            var body = HirBinder.Unwrap(arm.Body);
            var result = body is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }
                ? HirBinder.Unwrap(expr)
                : body;
            var scope = ctx.BoundModule.ScopeAt(result) ?? ctx.BoundModule.ScopeAt(body);
            AddEnumerableValueStep(ctx, result, scope, targetFqn, MutationOp.MatchArmResultStep);
        }
    }

    private static void AddEnumerableValueStep(
        Context ctx, BoundExpr value, BoundScope? scope, string targetFqn, MutationOp op)
    {
        if (value is not BoundLiteral { Kind: LiteralKind.Boolean } literal)
        {
            if (value is BoundPath or BoundReference or BoundCall or BoundRecord)
                AddVariantStep(ctx, value, scope, targetFqn, op);
            return;
        }
        var flipped = literal.Value == "true" ? "false" : "true";
        Emit(ctx, literal, literal with { Syntax = Synthesis.NoSyntax, Synthesized = true, Value = flipped },
            op, targetFqn, literal.Value, flipped, edit: source => source.Replace(literal, flipped));
    }

    // A replacement preserves membership only if another copy remains and the new value is already present.
    private static void ClaimUnchangedSetSteps(Context ctx, BoundSet set, HashSet<BoundNode> claimed)
    {
        var constants = new List<(BoundExpr Site, VariantDomain? Domain, string Name, string Next)>();
        foreach (var item in set.Elements)
        {
            var site = HirBinder.Unwrap(item);
            if (site is BoundLiteral { Kind: LiteralKind.Boolean } literal)
                constants.Add((site, null, literal.Value, literal.Value == "true" ? "false" : "true"));
            else if (site is BoundPath or BoundReference
                && ResolveVariantReference(ctx, site, ctx.BoundModule.ScopeAt(site)) is { Payload.Count: 0 } variant
                && NextVariant(variant) is { } next)
                constants.Add((site, variant.Domain, variant.VariantName, next));
        }

        var counts = constants.GroupBy(c => (c.Domain, c.Name)).ToDictionary(g => g.Key, g => g.Count());
        foreach (var (site, domain, name, next) in constants)
            if (counts[(domain, name)] > 1 && counts.ContainsKey((domain, next)))
                claimed.Add(site);
    }

    private static string? NextVariant(VariantReference r)
    {
        var order = new List<string>();
        foreach (var v in r.Domain.EffectiveVariants)
            if (r.DeclaredNames.Contains(v.Name) && PayloadSignaturesMatch(r.Payload, v.Fields, r.Shape))
                order.Add(v.Name);
        var index = order.IndexOf(r.VariantName);
        return index < 0 || order.Count < 2 ? null : order[(index + 1) % order.Count];
    }

    private static void AddVariantStep(
        Context ctx, BoundExpr cell, BoundScope? scope, string targetFqn, MutationOp op)
    {
        var reference = ResolveVariantReference(ctx, cell, scope);
        if (reference is not { } r || NextVariant(r) is not { } next) return;

        if (RenameVariant(cell, next) is not { } renamed) return;
        Emit(ctx, cell, renamed.Intended, op, targetFqn,
            AstShape.Format(cell), renamed.ReplacementText,
            edit: source => source.Rename(cell, next));
    }

    // ---- Rounding precision steps ----------------------------------------------

    private static void AddRoundingDigitSteps(Context ctx, BoundRounded rounded, string targetFqn)
    {
        if (rounded.Increment is null)
        {
            var places = rounded.DecimalPlaces;
            foreach (var step in new[] { (long)places - 1, (long)places + 1 })
            {
                if (step is < 0 or > int.MaxValue) continue;
                Emit(ctx, rounded, rounded with { Syntax = Synthesis.NoSyntax, Synthesized = true, DecimalPlaces = (int)step },
                    MutationOp.RoundingDigitStep, targetFqn, $"to {places}", $"to {step}",
                    edit: source => source.RoundingPlaces(rounded, step));
            }
            return;
        }

        if (HirBinder.Unwrap(rounded.Increment) is not BoundLiteral literal) return;
        foreach (var up in new[] { false, true })
        {
            var steppedText = IncrementLiteralText(literal.Value, up);
            var stepped = new BoundLiteral(Synthesis.NoSyntax, null, LiteralKind.Decimal, steppedText) { Synthesized = true };
            Emit(ctx, rounded, rounded with { Syntax = Synthesis.NoSyntax, Synthesized = true, Increment = stepped },
                MutationOp.RoundingDigitStep, targetFqn, $"by {literal.Value}", $"by {steppedText}",
                edit: source => source.Replace(literal, steppedText));
        }
    }

    private static string IncrementLiteralText(string rawValue, bool up)
    {
        var point = rawValue.IndexOf('.');
        if (point < 0) point = rawValue.Length;
        var digits = rawValue.Replace(".", "");
        point += up ? 1 : -1;
        var text = point <= 0 ? "0." + new string('0', -point) + digits
            : point >= digits.Length ? digits + new string('0', point - digits.Length) + ".0"
            : digits.Insert(point, ".");
        text = text.TrimStart('0');
        if (text.StartsWith(".", StringComparison.Ordinal)) text = "0" + text;
        return text;
    }

    // ---- Guard deletion --------------------------------------------------------

    private static void AddIfGuardDeletions(Context ctx, BoundBlock block, string targetFqn)
    {
        for (var i = 0; i < block.Statements.Length; i++)
        {
            if (block.Statements[i] is not BoundIf { Else: null } guard) continue;
            var statements = block.Statements.RemoveAt(i);
            var editedBlock = block with { Syntax = Synthesis.NoSyntax, Synthesized = true, Statements = statements };
            BoundNode target = block;
            BoundNode intended = editedBlock;
            if (block.Synthesized && ctx.ElseIfOwners.TryGetValue(block, out var ownerIf))
            {
                target = ownerIf;
                intended = ownerIf with { Syntax = Synthesis.NoSyntax, Synthesized = true, Else = editedBlock };
            }
            Emit(ctx, target, intended,
                MutationOp.GuardDeletion, targetFqn,
                $"if ({AstShape.Format(HirBinder.Unwrap(guard.Condition))}) {{ … }}", "(removed)",
                guard.Location, guard.End, edit: source => source.Remove(guard));
        }
    }

    private static void AddConditionNegation(Context ctx, BoundExpr condition, string targetFqn, bool isTernary = false)
    {
        if (HoldsAConditionEdit(condition)) return;
        var negated = new BoundUnary(Synthesis.NoSyntax, null, "!", condition) { Synthesized = true };
        var originalLabel = isTernary ? $"{AstShape.Format(condition)} ? …" : $"if ({AstShape.Format(condition)})";
        var mutatedLabel = isTernary ? $"{AstShape.Format(negated)} ? …" : $"if ({AstShape.Format(negated)})";
        Emit(ctx, condition, negated, MutationOp.ConditionNegation, targetFqn,
            originalLabel,
            mutatedLabel,
            edit: source => source.Negate(condition));
    }

    private static bool HoldsAConditionEdit(BoundNode root)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            if (node is BoundBinary binary
                && MutationOperatorSeam.ClassifyBinaryOperator(binary.Operator) is MutationOp.RelationalSwap or MutationOp.BooleanConnectiveSwap)
                return true;
            if (node is BoundUnary unary && MutationFunctions.IsNegation(unary.Operator))
                return true;
        }
        return false;
    }

    private static void AddArmGuardDeletions(Context ctx, BoundMatch match, string targetFqn)
    {
        for (var i = 0; i < match.Arms.Length; i++)
        {
            var arm = match.Arms[i];
            if (arm.Guard is not { } guard) continue;
            // `Case when(name)` with no guard after it reads `(name)` as the guard, so a binder named `when` keeps one.
            BoundExpr? kept = arm.Pattern.Binders.Any(binder => binder.Name == "when")
                ? new BoundLiteral(Synthesis.NoSyntax, null, LiteralKind.Boolean, "true") { Synthesized = true }
                : null;
            if (kept is not null && HirBinder.Unwrap(guard) is BoundLiteral { Kind: LiteralKind.Boolean, Value: "true" }) continue;
            var arms = match.Arms.SetItem(i, arm with { Guard = kept });
            var pattern = AstShape.Format(arm.Pattern);
            Emit(ctx, match, match with { Syntax = Synthesis.NoSyntax, Synthesized = true, Arms = arms },
                MutationOp.GuardDeletion, targetFqn,
                $"{pattern} when {AstShape.Format(HirBinder.Unwrap(guard))}", kept is null ? pattern : $"{pattern} when true",
                edit: source => kept is null ? source.RemoveGuard(arm) : source.Replace(guard, "true"));
        }
    }

    // ---- Order of decisions ----------------------------------------------------

    /// <summary>For each arm or row, the edits that move it after a later one that can take an input from it, the nearest
    /// first. Constants cannot rule out each pair, so the run keeps the nearest one that the comparison does not rule out
    /// (<c>MutationOutcomePolicy.Nearest</c>). An input decides between two only when both match it and no earlier unguarded one does. A later one that takes
    /// every input of this one is no candidate: a row that reaches this one tells that order apart
    /// (<c>TRULIC3005</c>).</summary>
    private static void AddReorders<T>(
        Context ctx, BoundExpr owner, ImmutableArray<T> entries, ImmutableArray<(DecisionRegion Region, bool Exact)> regions,
        string targetFqn, Func<T, string> head, Func<T, BoundExpr> result, Func<ImmutableArray<T>, BoundExpr> reordered)
        where T : BoundNode
    {
        for (var i = 0; i + 1 < entries.Length; i++)
        {
            for (var j = i + 1; j < entries.Length; j++)
            {
                if (regions[j].Exact && DecisionRegion.Covers(regions[j].Region, regions[i].Region)) break;
                if (DecisionRegion.Meet(regions[i].Region, regions[j].Region) is not { } both
                    || regions.Take(i).Any(earlier => earlier.Exact && DecisionRegion.Covers(earlier.Region, both))
                    || SameResult(result(entries[i]), result(entries[j])))
                    continue;
                var (first, second) = (head(entries[i]), head(entries[j]));
                var moved = entries.Skip(i).Take(j - i + 1).Cast<BoundNode>().ToArray();
                Emit(ctx, owner, reordered(entries.RemoveAt(i).Insert(j, entries[i])), MutationOp.ArmReorder, targetFqn,
                    $"{first}; {second}", $"{second}; {first}", entries[i].Location, entries[j].End,
                    edit: source => source.MoveFirstToLast(moved));
            }
        }
    }

    // Two results that read no name have one value wherever they stand.
    private static bool SameResult(BoundExpr a, BoundExpr b) =>
        AstShape.BoundDifference(a, b) is null
        && !HirWalk.DescendantsAndSelf(a).Any(node => node is BoundReference and not BoundConstReference);

    /// <summary>The edits that exchange two adjacent checks whose rejections differ: an input that fails both then
    /// gets the other rejection.</summary>
    private static void AddCheckReorders(
        Context ctx, ImmutableArray<BoundCheck> checks, Action<int, Func<MutationSource, IReadOnlyList<TextChange>?>> emit)
    {
        var failing = checks.Select(check => ctx.Regions.Failing(check.Condition)).ToArray();
        for (var i = 0; i + 1 < checks.Length; i++)
        {
            var (first, second) = (checks[i], checks[i + 1]);
            if (AstShape.BoundDifference(first.Rejects, second.Rejects) is null
                || DecisionRegion.Meet(failing[i].Region, failing[i + 1].Region) is not { } both
                || failing.Take(i).Any(earlier => earlier.Exact && DecisionRegion.Covers(earlier.Region, both)))
                continue;
            emit(i, source => source.Swap(first, second));
        }
    }

    private static string CheckText(BoundCheck check) => $"check {AstShape.Format(HirBinder.Unwrap(check.Condition))}";

    private static void AddDeclarationCheckReorders(Context ctx, BoundDecl declaration)
    {
        var checks = declaration switch
        {
            BoundFunctionDecl function => function.Checks,
            BoundRecordDecl record => record.Checks,
            BoundTypeAliasDecl alias => alias.Checks,
            _ => [],
        };
        var target = $"{ctx.ModuleName}.{declaration.Name}";
        ctx.Part = new MutationEditedPart.Checks();
        AddCheckReorders(ctx, checks, (i, edit) =>
        {
            var (first, second) = (checks[i], checks[i + 1]);
            Emit(ctx, [
                    (HirBinder.Unwrap(first.Condition), HirBinder.Unwrap(second.Condition)),
                    (HirBinder.Unwrap(first.Rejects), HirBinder.Unwrap(second.Rejects)),
                    (HirBinder.Unwrap(second.Condition), HirBinder.Unwrap(first.Condition)),
                    (HirBinder.Unwrap(second.Rejects), HirBinder.Unwrap(first.Rejects)),
                ], MutationOp.CheckReorder, target,
                $"{CheckText(first)}; {CheckText(second)}", $"{CheckText(second)}; {CheckText(first)}", first.Location, second.End, edit);
        });
    }

    // ---- Field updates ---------------------------------------------------------

    /// <summary>For each update of a <c>with</c>, the edit that drops it, and the edit that changes the number or the
    /// text it writes.</summary>
    private static void AddUpdateEdits(
        Context ctx, BoundNode owner, ImmutableArray<BoundExpr> updates, string targetFqn,
        Func<BoundExpr, ImmutableArray<BoundExpr>, (BoundNode Intended, Func<MutationSource, IReadOnlyList<TextChange>?> Edit)> without)
    {
        for (var i = 0; i < updates.Length; i++)
        {
            var update = updates[i];
            var text = AstShape.Format(update);
            var (intended, edit) = without(update, updates.RemoveAt(i));
            Emit(ctx, owner, intended, MutationOp.UpdateDeletion, targetFqn, text, "(removed)", update.Location, update.End, edit);

            var value = HirBinder.Unwrap(update switch
            {
                BoundFieldInit field => field.Value,
                BoundIndexedFieldUpdate indexed => indexed.Value,
                _ => update,
            });
            if (SteppedLiteral(ctx, value) is not var (stepped, written)) continue;
            Emit(ctx, value, stepped, MutationOp.UpdateLiteralStep, targetFqn, text,
                text.Substring(0, text.Length - AstShape.Format(value).Length) + written,
                edit: source => source.Replace(value, written));
        }
    }

    /// <summary>The literal that stands in for the number or the text <paramref name="value"/>: one more, or the empty
    /// text. A text that spells another type, such as a date, has no substitute that spells that type.</summary>
    private static (BoundExpr Intended, string Text)? SteppedLiteral(Context ctx, BoundExpr value)
    {
        var negative = value is BoundUnary { Operator: "-" };
        if ((negative ? HirBinder.Unwrap(((BoundUnary)value).Operand) : value) is not BoundLiteral literal) return null;
        if (literal.Kind is LiteralKind.Integer or LiteralKind.Decimal)
        {
            // The exact sum: the literal can hold more digits than any host number.
            var point = literal.Value.IndexOf('.');
            var decimals = point < 0 ? 0 : literal.Value.Length - point - 1;
            if (!BigInteger.TryParse(literal.Value.Replace(".", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return null;
            var next = (negative ? -number : number) + BigInteger.Pow(10, decimals);
            var digits = BigInteger.Abs(next).ToString(CultureInfo.InvariantCulture).PadLeft(decimals + 1, '0');
            var written = (next.Sign < 0 ? "-" : "") + (point < 0 ? digits : digits.Insert(digits.Length - decimals, "."));
            var magnitude = literal with { Syntax = Synthesis.NoSyntax, Synthesized = true, Value = written.TrimStart('-') };
            return (next.Sign < 0 ? new BoundUnary(Synthesis.NoSyntax, null, "-", magnitude) { Synthesized = true } : magnitude, written);
        }
        if (literal.Kind != LiteralKind.String || literal.Value.Length == 0
            || literal.Type is not { } type || ctx.Analysis.BaseTypeName(type) != "String")
            return null;
        return (literal with { Syntax = Synthesis.NoSyntax, Synthesized = true, Value = "" }, "\"\"");
    }

    // ---- Argument and parameter transposition ----------------------------------

    private static void AddArgumentTranspositions(Context ctx, BoundCall call, string targetFqn)
    {
        if (call.DottedTarget is not null && call.IsReceiverCall)
            return;
        var calleeNode = HirBinder.Unwrap(call.Callee);
        var receiver = call.DottedTarget is null ? calleeNode as BoundMemberAccess : null;
        if (receiver is not null && !call.IsReceiverCall)
            return;
        if (call.Target is not BoundDeclarationSymbol declared)
            return;
        if (FunctionNamed(ctx, declared.Module, declared.Name) is not { } callee)
            return;

        var written = new List<BoundExpr>();
        if (receiver is not null)
            written.Add(HirBinder.Unwrap(receiver.Object));
        foreach (var arg in call.Arguments)
            written.Add(HirBinder.Unwrap(arg));
        if (written.Count < 2 || callee.Parameters.Length != written.Count)
            return;

        for (var i = 0; i + 1 < written.Count; i++)
        {
            if (!callee.Parameters[i].Type.StructurallyEquals(callee.Parameters[i + 1].Type))
                continue;
            if (string.Equals(
                    LogicHasher.HirStructureFormOf(written[i]), LogicHasher.HirStructureFormOf(written[i + 1]),
                    StringComparison.Ordinal))
                continue;
            if (callee.Body is not null
                && CallsNothing(written[i]) && CallsNothing(written[i + 1])
                && !Shadows(callee.Body, callee.Parameters[i].Name, callee.Parameters[i + 1].Name)
                && ReadsSymmetrically(CalleeLogic(callee), callee.Parameters[i].Name, callee.Parameters[i + 1].Name))
                continue;

            var swappedArguments = new List<BoundExpr>(written);
            (swappedArguments[i], swappedArguments[i + 1]) = (swappedArguments[i + 1], swappedArguments[i]);
            var swapped = receiver is null
                ? call with
                {
                    Syntax = Synthesis.NoSyntax,
                    Synthesized = true,
                    Arguments = [.. swappedArguments],
                }
                : call with
                {
                    Syntax = Synthesis.NoSyntax,
                    Synthesized = true,
                    Callee = new BoundMemberAccess(Synthesis.NoSyntax, null, swappedArguments[0], receiver.Member, null) { Synthesized = true },
                    Arguments = [.. swappedArguments.Skip(1)],
                };
            var (first, second) = (written[i], written[i + 1]);
            var intoReceiver = receiver is not null && i == 0;
            Emit(ctx, call, swapped, MutationOp.ArgumentTransposition, targetFqn,
                AstShape.Format(call), AstShape.Format(swapped),
                edit: source => source.Swap(first, second, intoReceiver, PlainName(ctx, second)));
        }
    }

    private static BoundFunctionDecl? FunctionNamed(
        Context ctx, string moduleName, string name)
    {
        foreach (var m in ctx.AllModules)
        {
            if (!string.Equals(m.Name, moduleName, StringComparison.Ordinal))
                continue;
            var bound = ctx.BoundModuleOf(m);
            if (bound.Declaration<BoundFunctionDecl>(name) is { } fn)
                return fn;
        }
        return null;
    }

    private static void AddParameterTranspositions(Context ctx, BoundFunctionDecl function)
    {
        if (function.Body is null) return;
        for (var i = 0; i + 1 < function.Parameters.Length; i++)
        {
            var first = function.Parameters[i];
            var second = function.Parameters[i + 1];
            if (!first.Type.StructurallyEquals(second.Type)) continue;
            if (Shadows(function.Body, first.Name, second.Name)) continue;

            var reads = new List<BoundParameterReference>();
            CollectParameterReads(function.Body, first.Name, second.Name, reads);
            if (reads.Count == 0) continue;
            if (ReadsSymmetrically([function.Body], first.Name, second.Name)) continue;

            var type = first.Type.Spelling;
            var (firstName, secondName) = (first.Name, second.Name);
            var (target, from, to) = ($"{ctx.ModuleName}.{function.Name}", first.Location, second.End ?? second.Location);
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
                new MutationTextEdit(
                    source, ctx.WrittenModule, ctx.WrittenDeclaration, ctx.Part,
                    [.. renamed.SelectMany(changes => changes!)],
                    [.. reads.Select(read => ((BoundNode)read, (BoundNode)(new BoundUnresolvedReference(
                        Synthesis.NoSyntax, null,
                        string.Equals(read.Name, firstName, StringComparison.Ordinal) ? secondName : firstName)
                    {
                        Synthesized = true,
                    })))]),
                target, MutationOp.ParameterTransposition, from, to, original, swapped, ctx.SubjectKind));
        }
    }

    private static bool Shadows(BoundBlock body, string first, string second)
    {
        var binders = new HashSet<string>(StringComparer.Ordinal);
        CollectBinders(body, binders);
        return binders.Contains(first) || binders.Contains(second);
    }

    private static List<BoundNode> CalleeLogic(BoundFunctionDecl callee)
    {
        var logic = new List<BoundNode> { callee.Body! };
        foreach (var check in callee.Checks)
        {
            logic.Add(check.Condition);
            logic.Add(check.Rejects);
        }
        return logic;
    }

    private static bool ReadsSymmetrically(List<BoundNode> logic, string first, string second)
    {
        string Form(bool swap) => string.Join("|", logic.Select(node => LogicHasher.HirStructureFormOf(node, (child, form) =>
        {
            if (child is BoundParameterReference read && !read.Synthesized
                && (string.Equals(read.Name, first, StringComparison.Ordinal)
                    || string.Equals(read.Name, second, StringComparison.Ordinal)))
            {
                var spelled = swap
                    ? (string.Equals(read.Name, first, StringComparison.Ordinal) ? second : first)
                    : read.Name;
                return $"SwappedParam[{spelled}]";
            }
            string Pair(string operation, BoundExpr left, BoundExpr right)
            {
                var a = form(HirBinder.Unwrap(left));
                var b = form(HirBinder.Unwrap(right));
                var ordered = string.CompareOrdinal(a, b) <= 0 ? $"{a},{b}" : $"{b},{a}";
                return $"Commuted{operation}[{ordered}]";
            }

            if (child is BoundBinary { Synthesized: false } binary)
            {
                if (Commutes(binary)) return Pair(binary.Operator, binary.Left, binary.Right);
                if (binary.Operator is "==" or "!=")
                {
                    var left = HirBinder.Unwrap(binary.Left);
                    var right = HirBinder.Unwrap(binary.Right);
                    if (SortedParameter(left) is { } a && SortedParameter(right) is { } b)
                        return Pair(".sort" + binary.Operator, a, b);

                    // A plain projection cannot fail. Only the two lengths decide whether zip returns None.
                    var option = left is BoundNone ? right : right is BoundNone ? left : null;
                    if (option is BoundCall
                        {
                            Target: BoundIntrinsicSymbol { Name: "zip" },
                            Callee: BoundMemberAccess { Object: BoundParameterReference firstList },
                            Arguments: [BoundParameterReference secondList, BoundLambda
                                { Body: BoundBinderReference { Symbol: BoundLambdaParameterSymbol } }],
                        })
                        return Pair(".zipNone" + binary.Operator, firstList, secondList);
                }
            }
            if (child is BoundCall { Arguments.Length: 1 } call
                && !call.Synthesized
                && HirBinder.Unwrap(call.Callee) is BoundMemberAccess member
                && (call.DottedTarget is null && member.Member == "equalsIgnoringCase"
                    || call.Target is BoundIntrinsicSymbol { Name: "union" or "intersect" })
                && CallsNothing(member.Object) && CallsNothing(call.Arguments[0]))
                return Pair("." + member.Member, member.Object, call.Arguments[0]);
            return null;
        })));

        return string.Equals(Form(swap: false), Form(swap: true), StringComparison.Ordinal);
    }

    private static BoundParameterReference? SortedParameter(BoundExpr expression) =>
        expression is BoundCall
        {
            Target: BoundIntrinsicSymbol { Name: "sort" },
            Callee: BoundMemberAccess { Object: BoundParameterReference parameter },
            Arguments: [BoundLambda
            {
                Syntax: var selector,
                Body: BoundBinderReference { Symbol: BoundLambdaParameterSymbol { Index: 0 } read },
            }],
        } && ReferenceEquals(read.Lambda.Node, selector) ? parameter : null;

    private static bool Commutes(BoundBinary binary) => binary.Operator switch
    {
        "==" or "!=" => CallsNothing(binary),
        "+" or "*" => binary.Type?.Name.Format() is "Integer" or "Decimal" or "Rational" && CallsNothing(binary),
        _ => false,
    };

    private static bool CallsNothing(BoundNode root)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
            if (node is BoundCall)
                return false;
        return true;
    }

    private static void CollectParameterReads(
        BoundNode root, string first, string second, List<BoundParameterReference> reads)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(root))
        {
            if (node is BoundParameterReference read && !read.Synthesized
                && (string.Equals(read.Name, first, StringComparison.Ordinal)
                    || string.Equals(read.Name, second, StringComparison.Ordinal)))
            {
                reads.Add(read);
            }
        }
    }

    // ---- Rejection-kind substitution ------------------------------------------

    private static void AddRejectionSwaps(
        Context ctx, BoundExpr error, BoundScope? scope, string targetFqn)
    {
        var reference = ResolveVariantReference(ctx, error, scope);
        if (reference is not { } r) return;

        foreach (var candidate in r.Domain.EffectiveVariants)
        {
            if (string.Equals(candidate.Name, r.VariantName, StringComparison.Ordinal)) continue;
            if (!r.DeclaredNames.Contains(candidate.Name)) continue;
            if (!PayloadSignaturesMatch(r.Payload, candidate.Fields, r.Shape)) continue;

            if (RenameVariant(error, candidate.Name) is not { } renamed) continue;
            var name = candidate.Name;
            Emit(ctx, error, renamed.Intended, MutationOp.RejectionKindSwap, targetFqn,
                AstShape.Format(error), renamed.ReplacementText,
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
            VariantDomain domain, string variantName, IReadOnlyList<VariantField> payload,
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
        public IReadOnlyList<VariantField> Payload { get; }
        public ReferenceShape Shape { get; }
        public HashSet<string> DeclaredNames { get; }
    }

    private static VariantReference? ResolveVariantReference(
        Context ctx, BoundExpr node, BoundScope? scope)
    {
        string? head;
        string? ownerName;
        string variantName;
        ReferenceShape shape;

        switch (node)
        {
            case BoundPath { Parts.Length: >= 2 } path:
                head = path.Parts[0];
                ownerName = path.View is { } pathView ? WrittenOwners.PatternUnionOwner(pathView, ctx.Analysis) : null;
                variantName = path.Parts[path.Parts.Length - 1];
                shape = ReferenceShape.ValueOnly;
                break;
            case BoundFieldReference { WrittenWithSelf: true }:
                return null;
            case BoundReference id when !string.Equals(id.Name, "_", StringComparison.Ordinal):
                head = id.Name;
                ownerName = null;
                variantName = id.Name;
                shape = ReferenceShape.ValueOnly;
                break;
            case BoundCall call when call.WrittenCallPath is { Count: >= 2 } parts:
                head = parts[0];
                ownerName = call.View is { } callView ? WrittenOwners.PatternUnionOwner(callView, ctx.Analysis) : null;
                variantName = parts[parts.Count - 1];
                shape = ReferenceShape.Positional;
                break;
            case BoundCall call when call.DottedTarget is null
                                     && HirBinder.Unwrap(call.Callee) is BoundReference calleeRef
                                     && calleeRef is not BoundFieldReference { WrittenWithSelf: true }:
                head = calleeRef.Name;
                ownerName = null;
                variantName = calleeRef.Name;
                shape = ReferenceShape.Positional;
                break;
            case BoundRecord ctor:
            {
                var parts = ctor.Written.Head.Split('.');
                if (parts.Length < 2) return null; // a bare construction names a shape, not a variant
                head = parts[0];
                ownerName = ctor.View is { } ctorView ? WrittenOwners.PatternUnionOwner(ctorView, ctx.Analysis) : null;
                variantName = parts[parts.Length - 1];
                shape = ReferenceShape.Named;
                break;
            }
            default:
                return null;
        }

        if (node.View is { } nodeView && WrittenOwners.PatternOwnerPrefix(nodeView, ctx.Analysis) is not null) return null;

        if (scope is not null && MemberCallAnalyzer.HasInScope(scope, head)) return null;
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

    private static bool DefinesAliasRejection(BoundDecl declaration, BoundExpr rejectsExpr) =>
        declaration is BoundTypeAliasDecl && RejectionForms.Resolve(rejectsExpr) is { Owner: null };

    private static VariantDomain? SingleDomainNamed(Context ctx, string ownerName)
    {
        VariantDomain? found = null;
        foreach (var domain in ctx.Domains.Visible)
        {
            if (!string.Equals(domain.Name, ownerName, StringComparison.Ordinal)) continue;
            if (found is not null) return null; // ambiguous — decline
            found = domain;
        }
        // `reject WireId.OutOfRange` names an alias's own rejections (#751).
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
            var bound = ctx.BoundModuleOf(m);
            foreach (var decl in bound.Declarations)
            {
                if (domain.IsAliasRejection)
                {
                    ImmutableArray<BoundCheck> checks = decl switch
                    {
                        BoundTypeAliasDecl alias when string.Equals(alias.Name, domain.Name, StringComparison.Ordinal) => alias.Checks,
                        BoundRecordDecl record when record.Checks.Length > 0 && string.Equals(record.Name, domain.Name, StringComparison.Ordinal) => record.Checks,
                        _ => default,
                    };
                    if (!checks.IsDefault)
                    {
                        var inlineNames = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var check in checks)
                            if (check.RejectionForm is { Owner: null } form)
                                inlineNames.Add(form.Variant);
                        return inlineNames;
                    }
                }

                switch (decl)
                {
                    case BoundUnionDecl u when string.Equals(u.Name, domain.Name, StringComparison.Ordinal):
                    {
                        var names = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var v in u.Variants) names.Add(v.Name);
                        return names;
                    }
                    case BoundEnumDecl en when string.Equals(en.Name, domain.Name, StringComparison.Ordinal):
                    {
                        var names = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var member in en.Members) names.Add(member.Name);
                        return names;
                    }
                    case BoundErrorDecl e when string.Equals(e.Name, domain.Name, StringComparison.Ordinal):
                    {
                        var names = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var v in e.Variants) names.Add(v.Name);
                        return names;
                    }
                }
            }
            return null;
        }
        return null;
    }

    private static bool PayloadSignaturesMatch(
        IReadOnlyList<VariantField> original, IReadOnlyList<VariantField> candidate, ReferenceShape shape)
    {
        if (original.Count != candidate.Count) return false;
        switch (shape)
        {
            case ReferenceShape.ValueOnly:
                return original.Count == 0;
            case ReferenceShape.Positional:
                for (var i = 0; i < original.Count; i++)
                    if (!original[i].Type.Name.Equals(candidate[i].Type.Name))
                        return false;
                return true;
            case ReferenceShape.Named:
                foreach (var field in original)
                {
                    VariantField? match = null;
                    foreach (var c in candidate)
                    {
                        if (!string.Equals(c.Name, field.Name, StringComparison.Ordinal)) continue;
                        match = c;
                        break;
                    }
                    if (match is null || !field.Type.Name.Equals(match.Type.Name))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }

    private readonly record struct RenamedVariant(BoundExpr Intended, string ReplacementText);

    private static RenamedVariant? RenameVariant(BoundExpr node, string newName)
    {
        switch (node)
        {
            case BoundPath { Parts.Length: >= 2 } path:
            {
                var intended = new BoundPath(
                    Synthesis.NoSyntax, null, [.. path.Parts.Take(path.Parts.Length - 1), newName], null, null)
                {
                    Synthesized = true,
                };
                return new RenamedVariant(intended, AstShape.Format(intended));
            }
            case BoundReference when node is not BoundFieldReference { WrittenWithSelf: true }:
            {
                var intended = new BoundUnresolvedReference(Synthesis.NoSyntax, null, newName) { Synthesized = true };
                return new RenamedVariant(intended, newName);
            }
            case BoundCall call when call.WrittenCallPath is { Count: >= 2 } parts:
            {
                var callee = new BoundPath(
                    Synthesis.NoSyntax, null, [.. parts.Take(parts.Count - 1), newName], null, null)
                {
                    Synthesized = true,
                };
                var intended = call with { Syntax = Synthesis.NoSyntax, Synthesized = true, Callee = callee };
                return new RenamedVariant(intended, AstShape.Format(intended));
            }
            case BoundCall call when call.DottedTarget is null
                                     && HirBinder.Unwrap(call.Callee) is BoundReference calleeRef
                                     && calleeRef is not BoundFieldReference { WrittenWithSelf: true }:
            {
                var callee = new BoundUnresolvedReference(Synthesis.NoSyntax, null, newName) { Synthesized = true };
                var intended = call with { Syntax = Synthesis.NoSyntax, Synthesized = true, Callee = callee };
                return new RenamedVariant(intended, AstShape.Format(intended));
            }
            case BoundRecord ctor:
            {
                var originalTypeName = ctor.Written.TypeName;
                var parts = originalTypeName.Head.Split('.');
                if (parts.Length < 2) return null;
                parts[parts.Length - 1] = newName;
                var renamedTypeName = new TypeName(string.Join(".", parts), originalTypeName.Arguments);
                var renamedBoundType = BoundType.Named(
                    renamedTypeName, new BoundTypeIdentity.BuiltIn(renamedTypeName.Head), [], Synthesis.NoSyntax.Location);
                var intended = ctor with
                {
                    Syntax = Synthesis.NoSyntax,
                    Synthesized = true,
                    Written = new BoundTypeRef(Synthesis.NoSyntax, renamedBoundType) { Synthesized = true },
                };
                var originalText = AstShape.Format(ctor);
                var originalPrefix = originalTypeName.Format();
                var replacementText = originalPrefix.Length > 0 && originalText.StartsWith(originalPrefix, StringComparison.Ordinal)
                    ? renamedTypeName.Format() + originalText.Substring(originalPrefix.Length)
                    : AstShape.Format(intended);
                return new RenamedVariant(intended, replacementText);
            }
            default:
                return null;
        }
    }

    // ---- Arrow edits (#744) ---------------------------------------------------

    private static void AddEventEdits(Context ctx, BoundNode owner, ImmutableArray<BoundStmt> statements,
        string target, Func<ImmutableArray<BoundStmt>, BoundNode> replace)
    {
        for (var i = 0; i < statements.Length; i++)
        {
            if (statements[i] is not BoundEmit first) continue;
            var text = AstShape.Format(first.Event);
            Emit(ctx, owner, replace(statements.RemoveAt(i)), MutationOp.EventDeletion, target,
                text, "(removed)", first.Location, first.End, source => source.Remove(first));
            if (i + 1 >= statements.Length || statements[i + 1] is not BoundEmit second
                || AstShape.Difference(first.Event, second.Event) is null) continue;
            var next = AstShape.Format(second.Event);
            Emit(ctx, owner, replace(statements.SetItem(i, second).SetItem(i + 1, first)), MutationOp.EventReorder,
                target, $"{text}; {next}", $"{next}; {text}", first.Location, second.End,
                source => source.Swap(first.Event, second.Event));
        }
    }

    private static void AddArrowEdits(Context ctx, BoundDecl declaration)
    {
        var (name, transitions, stateUnion) = declaration switch
        {
            BoundUnionDecl { Transitions: { } t } union => (union.Name, t, union.Name),
            BoundRecordDecl { Transitions: { } t } record => (record.Name, t, FieldTypeName(record.Fields, t.TargetField)),
            _ => (null, null, null),
        };
        if (name is null || transitions is null) return;
        var targetFqn = $"{ctx.ModuleName}.{name}";
        var domain = stateUnion is null ? null : SingleDomainNamed(ctx, stateUnion);

        var cases = TransitionTargets.EnteredCasesOf(ctx.Analysis);
        var chained = new HashSet<BoundTransitionEntry>();
        foreach (var entry in transitions.Entries)
            if (entry.Arrows.Any(arrow => arrow.Guard is not null) || entry.OtherwiseRejects is not null)
                chained.Add(entry);
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                if (group.Facts.Where(f => string.Equals(f.Name, fact.Name, StringComparison.Ordinal))
                    .Any(f => f.Arrows.Any(arrow => arrow.Guard is not null)))
                    chained.Add(fact);

        // A fact's arrows (#744) are edited as a transition's are.
        foreach (var entry in transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts)))
        {
            // An inherited arrow (#744, Q5) is edited in its union's block.
            if (entry.Arrows.Any(arrow => arrow.Inherited)) continue;
            foreach (var arm in entry.Clauses is { } clauses ? [clauses] : entry.Arrows)
            {
                AddClauseEdits(ctx, arm, onlyClause: entry.Clauses is { Updates.Length: 1, Events.IsEmpty: true, Checks.IsEmpty: true, Fulfills.IsEmpty: true }, targetFqn);
                if (arm.Events.IsEmpty) continue;
                if (entry.Clauses is { Events.Length: 1, Checks.IsEmpty: true, Updates.IsEmpty: true, Fulfills.IsEmpty: true }
                    && transitions.WrittenSyntax is { } block)
                {
                    var value = arm.Events[0];
                    var emit = new BoundEmit(value.Syntax.FirstAncestor(SyntaxKind.EmitStatement)!, value);
                    if (entry.Parameters.IsEmpty)
                    {
                        var original = StructuralHir.Transitions(block);
                        var without = original with { Entries = [.. original.Entries.Where(e => e.Syntax != entry.Syntax)] };
                        Emit(ctx, transitions, without, MutationOp.EventDeletion, targetFqn,
                            AstShape.Format(value), "(removed)", emit.Location, emit.End, source => source.Replace(entry, ""));
                    }
                    else
                    {
                        // A bare decoration cannot parse. A metadata clause keeps the extra parameters without a runtime effect.
                        Emit(ctx, arm, arm with { Events = [] }, MutationOp.EventDeletion, targetFqn,
                            AstShape.Format(value), "(removed)", emit.Location, emit.End, source => source.Replace(emit, "fulfills(\"\")"));
                    }
                    continue;
                }
                AddEventEdits(ctx, arm, [.. arm.Events.Select(value => new BoundEmit(value.Syntax.FirstAncestor(SyntaxKind.EmitStatement)!, value))],
                    targetFqn, edited => arm with
                    {
                        Syntax = Synthesis.NoSyntax, Synthesized = true,
                        Events = [.. edited.Cast<BoundEmit>().Select(e => e.Event)],
                    });
            }
            for (var i = 0; i < entry.Arrows.Length; i++)
            {
                var arrow = entry.Arrows[i];
                if (domain is not null && arrow.Target is { } target
                    && (chained.Contains(entry) || !arrow.IsPlain(cases)))
                    AddArrowTargetSwap(ctx, domain, arrow, HirBinder.Unwrap(target), targetFqn);

                if (arrow.Guard is { } guard)
                {
                    var unwrappedGuard = HirBinder.Unwrap(guard);
                    var written = AstShape.Format(unwrappedGuard);
                    var withoutGuard = arrow with { Syntax = Synthesis.NoSyntax, Synthesized = true, Guard = null };
                    Emit(ctx, arrow, withoutGuard, MutationOp.ArrowGuardEdit, targetFqn,
                        ArrowText(arrow), ArrowText(withoutGuard),
                        unwrappedGuard.Location, unwrappedGuard.End, edit: source => source.RemoveGuard(arrow));
                    var negated = new BoundUnary(Synthesis.NoSyntax, null, "!", unwrappedGuard) { Synthesized = true };
                    Emit(ctx, unwrappedGuard, negated, MutationOp.ArrowGuardEdit, targetFqn,
                        $"when {written}", $"when {AstShape.Format(negated)}",
                        edit: source => source.Negate(unwrappedGuard));
                }

                for (var j = i + 1; j < entry.Arrows.Length; j++)
                {
                    var later = entry.Arrows[j];
                    if (!ShareASource(later, arrow))
                        continue;
                    if (arrow.IsPlain(cases) && later.IsPlain(cases))
                        break;
                    var swappedArrows = entry.Arrows.SetItem(i, later).SetItem(j, arrow);
                    Emit(ctx, entry, entry with { Syntax = Synthesis.NoSyntax, Synthesized = true, Arrows = swappedArrows },
                        MutationOp.ArrowReorder, targetFqn,
                        $"{ArrowText(arrow)}; {ArrowText(later)}",
                        $"{ArrowText(later)}; {ArrowText(arrow)}",
                        arrow.Location, later.End, edit: source => source.Swap(arrow, later));
                    break;
                }
            }
        }
    }

    private static void AddClauseEdits(Context ctx, BoundTransitionArrow arm, bool onlyClause, string targetFqn)
    {
        BoundTransitionArrow Made(BoundTransitionArrow edited) => edited with { Syntax = Synthesis.NoSyntax, Synthesized = true };
        AddCheckReorders(ctx, arm.Checks, (i, edit) =>
        {
            var (first, second) = (arm.Checks[i], arm.Checks[i + 1]);
            Emit(ctx, arm, Made(arm with { Checks = arm.Checks.SetItem(i, second).SetItem(i + 1, first) }), MutationOp.CheckReorder, targetFqn,
                $"{CheckText(first)}; {CheckText(second)}", $"{CheckText(second)}; {CheckText(first)}", first.Location, second.End, edit);
        });
        AddUpdateEdits(ctx, arm, [.. arm.Updates], targetFqn, (update, updates) =>
            (Made(arm with { Updates = [.. updates.Cast<BoundFieldInit>()] }), source => updates.IsEmpty
                ? source.RemoveUpdates(arm, onlyClause)
                : source.RemoveListed(update, arm.Updates)));
    }

    private static bool ShareASource(BoundTransitionArrow a, BoundTransitionArrow b) =>
        a.FromAny || b.FromAny
            ? !a.FromInit && !b.FromInit
            : a.ChainSources.Intersect(b.ChainSources).Any();

    private static string? FieldTypeName(ImmutableArray<BoundField> fields, string? field)
    {
        if (field is null) return null;
        foreach (var f in fields)
            if (string.Equals(f.Name, field, StringComparison.Ordinal))
                return f.Type.Arity == 0 ? f.Type.Head : null;
        return null;
    }

    private static void AddArrowTargetSwap(
        Context ctx, VariantDomain domain, BoundTransitionArrow arrow, BoundExpr target, string targetFqn)
    {
        var variantName = target switch
        {
            BoundFieldReference { WrittenWithSelf: true } => null,
            BoundReference id when !string.Equals(id.Name, "_", StringComparison.Ordinal) => id.Name,
            BoundPath { Parts.Length: 2 } path
                when string.Equals(path.Parts[0], domain.Name, StringComparison.Ordinal) => path.Parts[1],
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
        if (RenameVariant(target, next) is not { } renamed) return;
        Emit(ctx, target, renamed.Intended, MutationOp.ArrowTargetSwap, targetFqn,
            ArrowText(arrow), ArrowText(arrow with { Target = renamed.Intended }),
            edit: source => source.Rename(target, next));
    }

    private static string ArrowText(BoundTransitionArrow arrow)
    {
        var sources = arrow.Synthesized
            ? (arrow.FromInit ? "init" : arrow.FromAny ? "_" : string.Join(", ", arrow.Sources))
            : string.Join(", ", arrow.ChainSources);
        var target = arrow.Target is { } t ? AstShape.Format(HirBinder.Unwrap(t))
            : arrow.Updates.Length > 0
                ? "with { " + string.Join(", ", arrow.Updates.Select(update =>
                    $"{string.Join(".", update.Path)}: {AstShape.Format(HirBinder.Unwrap(update.Value))}")) + " }"
                : "unchanged";
        return arrow.Guard is { } guard
            ? $"{sources} => {target} when {AstShape.Format(HirBinder.Unwrap(guard))}"
            : $"{sources} => {target}";
    }

    // ---- Emission -------------------------------------------------------------

    private static void Emit(
        Context ctx, BoundNode target, BoundNode intended, MutationOp op, string targetFqn,
        string original, string replacementText, Func<MutationSource, IReadOnlyList<TextChange>?> edit,
        string? removedOperand = null, string? removedConnective = null) =>
        Emit(ctx, target, intended, op, targetFqn, original, replacementText, target.Location, target.End, edit,
            removedOperand, removedConnective);

    /// <summary>Adds the variant that <paramref name="edit"/> writes as an edit of the module's text, in the part of
    /// the declaration that holds <paramref name="target"/>; its new parse must read <paramref name="intended"/> in
    /// the place of <paramref name="target"/> (<see cref="MutationTextEdit.Intended"/>). A site whose edit is null,
    /// because the parser made it up and it has no text of its own, gets no variant. Without the text, the variant
    /// names the mutation and has no module (<see cref="MutationVariant.Unwritten"/>).</summary>
    private static void Emit(
        Context ctx, BoundNode target, BoundNode intended, MutationOp op, string targetFqn,
        string original, string replacementText, SourceLocation location, SourceLocation? end,
        Func<MutationSource, IReadOnlyList<TextChange>?> edit,
        string? removedOperand = null, string? removedConnective = null) =>
        Emit(ctx, [(target, intended)], op, targetFqn, original, replacementText, location, end, edit, removedOperand, removedConnective);

    private static void Emit(
        Context ctx, IReadOnlyList<(BoundNode Target, BoundNode Intended)> edited, MutationOp op, string targetFqn,
        string original, string replacementText, SourceLocation location, SourceLocation? end,
        Func<MutationSource, IReadOnlyList<TextChange>?> edit,
        string? removedOperand = null, string? removedConnective = null)
    {
        if (ctx.Source is not { } source)
        {
            ctx.Results.Add(MutationVariant.Unwritten(
                targetFqn, op, location, end, original, replacementText, ctx.SubjectKind, removedOperand, removedConnective));
            return;
        }
        if (edit(source) is not { } changes || PartOf(ctx, source, edited[0].Target, changes) is not { } part)
            return;
        ctx.Results.Add(MutationVariant.Edited(
            new MutationTextEdit(source, ctx.WrittenModule, ctx.WrittenDeclaration, part, changes, edited),
            targetFqn, op, location, end, original, replacementText, ctx.SubjectKind, removedOperand, removedConnective));
    }

    /// <summary>The part of the declaration in hand that <paramref name="changes"/> edit: the part of the code root,
    /// or else, in a transition, the written node <paramref name="target"/> when its text holds every change.</summary>
    private static MutationEditedPart? PartOf(
        Context ctx, MutationSource source, BoundNode target, IReadOnlyList<TextChange> changes)
    {
        if (ctx.Part is { } part)
            return part;
        if (source.Written(target) is not { } written
            || changes.Any(change => change.Span.Start < written.Span.Start || change.Span.End > written.Span.End))
            return null;
        return new MutationEditedPart.Transitions();
    }

    internal static MutationSubjectKind SubjectKindOf(DeclarationSyntax declaration) => declaration switch
    {
        FunctionDeclarationSyntax => MutationSubjectKind.Function,
        TypeAliasDeclarationSyntax => MutationSubjectKind.TypeAlias,
        ShapeDeclarationSyntax => MutationSubjectKind.Shape,
        EntityDeclarationSyntax => MutationSubjectKind.Entity,
        UnionDeclarationSyntax => MutationSubjectKind.Union,
        _ => MutationSubjectKind.Unknown,
    };

    private static MutationSubjectKind SubjectKindOf(BoundDecl declaration) => declaration switch
    {
        BoundFunctionDecl => MutationSubjectKind.Function,
        BoundTypeAliasDecl => MutationSubjectKind.TypeAlias,
        BoundShapeDecl => MutationSubjectKind.Shape,
        BoundEntityDecl => MutationSubjectKind.Entity,
        BoundUnionDecl => MutationSubjectKind.Union,
        _ => MutationSubjectKind.Unknown,
    };

    private static HashSet<string> VisibleFunctionNames(
        BoundModule module, IReadOnlyList<ParsedModule> allModules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var decl in module.Declarations)
            if (decl is BoundFunctionDecl fn) names.Add(fn.Name);
        foreach (var import in module.Imports)
        {
            foreach (var m in allModules)
            {
                if (!string.Equals(m.Name, import.Module, StringComparison.Ordinal)) continue;
                if (VariantDomains.TryModuleSyntax(m) is { } syntax)
                    foreach (var decl in syntax.Declarations)
                        if (decl is FunctionDeclarationSyntax { Name: { } name }) names.Add(name);
                break;
            }
        }
        return names;
    }

    private sealed class BlockByReference : IEqualityComparer<BoundBlock>
    {
        public static readonly BlockByReference Instance = new();
        public bool Equals(BoundBlock? x, BoundBlock? y) => ReferenceEquals(x, y);
        public int GetHashCode(BoundBlock obj) => RuntimeHelpers.GetHashCode(obj);
    }

    private sealed class Context
    {
        public MutationSubjectKind SubjectKind { get; set; }

        public HashSet<BoundNode> Claimed { get; set; } = new(SameSyntax.Instance);

        public Dictionary<BoundBlock, BoundIf> ElseIfOwners { get; } = new(BlockByReference.Instance);

        /// <summary>The parameters and locals of the declaration in hand (<see cref="LocalNamesOf"/>).</summary>
        public HashSet<string> LocalNames { get; set; } = new(StringComparer.Ordinal);

        /// <summary>The text of the module, when the caller gave it.</summary>
        public MutationSource? Source { get; }

        public BoundDecl? Declaration { get; set; }

        public ParsedModule WrittenModule => BoundModule.Syntax;

        public SyntaxNode WrittenDeclaration => Declaration!.Syntax;

        public string ModuleName => BoundModule.Name;

        /// <summary>The part of <see cref="Declaration"/> that holds the code root of the sites in hand, or null
        /// when a text edit does not change it yet.</summary>
        public MutationEditedPart? Part { get; set; }

        public Context(
            BoundModule boundModule, IReadOnlyList<ParsedModule> allModules, ModuleAnalysis analysis,
            VariantDomainIndex domains, ISet<string> boundNames, HashSet<string> visibleFunctionNames,
            MutationSource? source)
        {
            BoundModule = boundModule;
            AllModules = allModules;
            Analysis = analysis;
            Domains = domains;
            BoundNames = boundNames;
            VisibleFunctionNames = visibleFunctionNames;
            Source = source;
            Regions = new DecisionRegion.Reader(boundModule);
            foreach (var domain in domains.Domains)
                foreach (var variant in domain.EffectiveVariants)
                    VariantNames.Add(variant.Name);
        }

        public BoundModule BoundModule { get; }
        public IReadOnlyList<ParsedModule> AllModules { get; }
        public ModuleAnalysis Analysis { get; }

        public BoundModule BoundModuleOf(ParsedModule module) =>
            ReferenceEquals(module, BoundModule.Syntax) || ReferenceEquals(module, Analysis.Module)
                ? BoundModule
                : BoundModule.Declaring(module);

        public VariantDomainIndex Domains { get; }
        public ISet<string> BoundNames { get; }
        public DecisionRegion.Reader Regions { get; }
        public HashSet<string> VisibleFunctionNames { get; }

        public HashSet<string> VariantNames { get; } = new(StringComparer.Ordinal);
        public List<MutationVariant> Results { get; } = new();
    }
}
