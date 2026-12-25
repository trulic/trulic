using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

public static class NumericNarrowingAnalyzer
{
    private enum Surface { Executable, Forall }

    private static readonly Dictionary<string, string> EmptyScope = new(0, StringComparer.Ordinal);
    private static readonly Dictionary<string, WrittenType> NoTypes = new(0, StringComparer.Ordinal);
    private static readonly Dictionary<string, BoundType> NoBoundTypes = new(0, StringComparer.Ordinal);

    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, SymbolTable symbols, IReadOnlyList<ParsedModule>? allModules = null)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));
        var modules = allModules ?? [module];
        var (diagnostics, afterTyping) = Analyze(HirBinder.Bind(module, modules), symbols);
        return [.. diagnostics, .. afterTyping];
    }

    internal static (IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<Diagnostic> AfterTyping) Analyze(
        BoundModule hir,
        SymbolTable symbols,
        VisibleAliases? precomputedVisibleAliases = null)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));
        if (symbols is null) throw new ArgumentNullException(nameof(symbols));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        IReadOnlyList<ParsedModule> modules = analysis.BuiltOver.Count > 0 ? analysis.BuiltOver : [analysis.Module];

        var lookup = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
        foreach (var m in modules)
            if (!lookup.ContainsKey(m.Name))
                lookup[m.Name] = m;

        var unannotatedLets = UnannotatedLetValues(hir);
        var ctx = new Context(
            hir,
            symbols,
            analysis,
            lookup,
            hir.Name,
            new HashSet<BoundNode>(SameSyntax.Instance),
            diagnostics)
        {
            InferredLetValues = unannotatedLets.Values,
            InferredLetLeaves = unannotatedLets.Leaves,
            VisibleAliases = precomputedVisibleAliases ?? VisibleAliases.For(analysis.Module, modules),
        };

        foreach (var decl in hir.TargetDeclarations)
        {
            var (declName, typeParams, fields, transitions) = decl switch
            {
                BoundShapeDecl s => (s.Name, (IReadOnlyList<string>)s.TypeParameters, s.Fields, s.Transitions),
                BoundEntityDecl e => (e.Name, (IReadOnlyList<string>)e.TypeParameters, e.Fields, e.Transitions),
                BoundUnionDecl u => (u.Name, (IReadOnlyList<string>)u.TypeParameters, ImmutableArray<BoundField>.Empty, u.Transitions),
                _ => ((string?)null, (IReadOnlyList<string>?)null, ImmutableArray<BoundField>.Empty, (BoundTransitions?)null),
            };
            if (declName is null || typeParams is null || transitions is null)
                continue;

            ScopeType? fromStateType = transitions.WholeRecord ? null
                : transitions.TargetField is { } governed
                    ? fields.FirstOrDefault(f => f.Name == governed)?.Type.AsScopeType
                    : ScopeType.Of(WrittenType.Simple(declName));
            var claimRowCtx = ctx with { Surface = Surface.Forall };
            foreach (var (rows, rowCtx) in transitions.Verify.Select(block => (block.Rows, ctx))
                         .Concat(transitions.Forall.Select(block => (block.Rows, claimRowCtx))))
            {
                foreach (var row in rows)
                {
                    if (row.ObservationIn(hir) is { } query)
                    {
                        CheckFunctionExamples([row], query, rowCtx);
                        continue;
                    }
                    var unions = TransitionFacts.UnionsIn(rowCtx.Analysis);
                    if (TransitionFacts.SequenceOf(row) is { } sequenceExpr
                        && TransitionFacts.GroupOf(transitions, sequenceExpr, rowCtx.Analysis, unions) is { } group
                        && (group.Union.Bind(rowCtx.Analysis) ?? rowCtx.Analysis.BindTypeNamed(group.Union.Head, group.Union.Location)) is { } unionBound)
                    {
                        if (unions(group.Union.Head) is { TypeCases.Count: > 0 })
                            TargetExpectedLists(
                                sequenceExpr,
                                ScopeType.Of(BoundType.Made("List", new BoundTypeIdentity.BuiltIn("List"), [unionBound], sequenceExpr.Location)),
                                rowCtx);
                        for (var i = 0; i < sequenceExpr.Elements.Length; i++)
                            CheckValue(sequenceExpr.Elements[i], ScopeType.Of(unionBound), rowCtx,
                                $"fact {i + 1} of a row of '{declName}'");
                    }
                    if (TransitionFacts.FromStateOf(row) is { } fromExpr
                        && fromStateType is not null)
                        CheckValue(fromExpr, fromStateType, rowCtx, TransitionFacts.FromStatePosition(declName));
                    var entryName = row.CalledTransition;
                    // A row of a generic host runs the instance that its subject spells.
                    var instance = typeParams.Count > 0 && entryName is not null && row.Inputs.Length > 0
                        ? UnwrapExpr(row.Inputs[0].Value).Type
                        : null;
                    if ((row.IsFactSequence || entryName is not null)
                        && (instance is { TypeArguments.Count: > 0 }
                            ? ScopeType.Of(instance)
                            : TransitionFacts.ExpectedValueType(declName, typeParams) is { } declaredResult
                                ? ScopeType.Of(declaredResult)
                                : null) is { } result)
                    {
                        if (row.Expectation.Equality is { } expected)
                            CheckValue(expected, result, rowCtx, TransitionFacts.ExpectedValuePosition(declName));
                        if (row.Expectation.PatternItems is { } items && result.Bind(rowCtx.Analysis) is { } resultType)
                        {
                            foreach (var item in items)
                                if (item.Field is { Path.Length: > 0 } field
                                    && HirTyping.ExpectedFieldType(resultType, field.Path, field.Location, rowCtx.Analysis) is { } declared)
                                    CheckValue(field.Value, declared, rowCtx,
                                        $"field '{string.Join(".", field.Path)}' of {TransitionFacts.ExpectedValuePosition(declName)}");
                        }
                    }
                    if (entryName is null)
                        continue;
                    if (row.Inputs.Length > 0)
                        rowCtx.NotCalls.Add(UnwrapExpr(row.Inputs[0].Value));
                    foreach (var slot in DeclaredRowSlots(row, rowCtx))
                        if ((NamesAny(slot.Declared, typeParams)
                                ? InstantiatedFieldSlot(slot.Value, slot.Declared, typeParams, instance, rowCtx)
                                : slot.Declared) is { } slotType)
                            CheckValue(slot.Value, slotType, rowCtx, slot.Slot.SourceIn($"transition '{entryName}'"));
                }
            }
        }

        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl { Synthesized: false } func:
                    if (func.Body is { } body && func.ReturnType.AsScopeType is { } returnType)
                        WalkReturns(body, returnType, isReturnPosition: true, ctx);
                    CheckRowInputs(func, ctx);
                    break;

                case BoundConstDecl constant:
                    if (constant.Type.AsScopeType is { } constantSlot)
                        CheckValue(constant.Value, constantSlot, ctx, $"constant '{constant.Name}'");
                    break;

                case BoundTypeAliasDecl alias:
                    // The type checker reports a check that chooses between rejections.
                    foreach (var check in alias.Checks.Where(check => !IsBranching(UnwrapExpr(check.Rejects))))
                        CheckAtItsSlot(check.Rejects, ctx, $"the message of a check of '{alias.Name}'");
                    foreach (var row in alias.Verify.SelectMany(b => b.Rows))
                    {
                        foreach (var slot in DeclaredRowSlots(row, ctx))
                            CheckValue(slot.Value, slot.Declared, ctx, $"input of type alias '{alias.Name}'");
                        if (row.Expectation.Equality is { } expected && alias.Base.AsScopeType is { } baseSlot)
                            CheckValue(expected, baseSlot, ctx,
                                $"expected value of type alias '{alias.Name}'");
                    }
                    break;

                case BoundShapeDecl s:
                    WalkStructureMembers(s.Name, s.Fields, s.Examples, s.Transitions, ctx);
                    break;

                case BoundEntityDecl e:
                    WalkStructureMembers(e.Name, e.Fields, e.Examples, e.Transitions, ctx);
                    break;

                case BoundUnionDecl u:
                    WalkStructureMembers(u.Name, ImmutableArray<BoundField>.Empty, ImmutableArray<BoundExample>.Empty, u.Transitions, ctx, u);
                    break;
            }
        }

        var claimNodes = new HashSet<BoundNode>(SameSyntax.Instance);
        foreach (var root in ClaimRoots(hir))
        {
            claimNodes.Add(root.Node);
            if (root.PayloadOnly)
                ctx.NotCalls.Add(root.Node is BoundExpr rootExpr ? UnwrapExpr(rootExpr) : root.Node);
            var claimCtx = ctx with { Surface = Surface.Forall, RootScope = root.Scope };
            WalkValueSites(root.Node, claimCtx);
            WalkPatternSites(root.Node, claimCtx);
        }

        foreach (var root in NonClaimRoots(hir))
        {
            if (claimNodes.Contains(root.Node))
                continue;
            if (root.PayloadOnly)
                ctx.NotCalls.Add(root.Node is BoundExpr rootExpr ? UnwrapExpr(rootExpr) : root.Node);
            if (root.Expectation && root.Node is BoundExpr expectedNode
                && UnwrapExpr(expectedNode) is BoundFieldInit field
                && analysis.Facts.SlotAt(UnwrapExpr(field.Value).Syntax) is { } fieldSlot)
                TargetExpectedLists(field.Value, fieldSlot, ctx);
            if (root.Predicate && root.Node is BoundExpr predicate && IsBranching(UnwrapExpr(predicate)))
                foreach (var leaf in BranchLeaves(UnwrapExpr(predicate)))
                    ReportIfKindsDiffer(leaf, WrittenType.Simple("Boolean"), ctx with { RootScope = root.Scope }, null);
            WalkValueSites(root.Node, ctx with { RootScope = root.Scope, Lowered = root.Lowered });
            WalkPatternSites(root.Node, ctx);
        }

        foreach (var targeted in ctx.ListSlotOfFold)
        {
            if (targeted.Value.Bind(analysis) is { } accumulator
                && analysis.ResolveBaseType(accumulator)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] }
                && analysis.ResolveBaseType(element)?.Base.Identity is BoundTypeIdentity.Declared
                && targeted.Key.View is CallExpressionSyntax foldCall)
            {
                analysis.PublishFoldSlot(foldCall, accumulator);
            }
        }
        return (diagnostics, ctx.AfterTyping);
    }

    private readonly record struct WalkRoot(
        BoundNode Node,
        IReadOnlyDictionary<string, string> Scope,
        bool Lowered = true,
        bool Expectation = false,
        bool PayloadOnly = false,
        bool Predicate = false);

    private static IEnumerable<WalkRoot> ClaimRoots(BoundModule hir)
    {
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    foreach (var block in fn.Forall)
                    {
                        var scope = FunctionClaimScope(block, fn);
                        if (block.Where is { } where)
                            yield return new WalkRoot(where, scope, Lowered: false);
                        foreach (var root in RowRoots(block.Rows, scope, transitionRows: false, wholeRecord: false, lowered: false))
                            yield return root;
                    }
                    break;

                case BoundRecordDecl { Transitions: { } recordTransitions } record:
                    foreach (var root in TransitionClaimRoots(recordTransitions, record.Name))
                        yield return root;
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions } union:
                    foreach (var root in TransitionClaimRoots(unionTransitions, union.Name))
                        yield return root;
                    break;
            }
        }
    }

    private static Dictionary<string, string> FunctionClaimScope(BoundForall block, BoundFunctionDecl fn)
    {
        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            var declared = binding.WrittenType?.Head
                ?? fn.Parameters.FirstOrDefault(p => string.Equals(p.Name, binding.Name, StringComparison.Ordinal))?.Type.Head;
            scope[binding.Name] = declared ?? "";
        }
        return scope;
    }

    private static IEnumerable<WalkRoot> TransitionClaimRoots(BoundTransitions transitions, string hostName)
    {
        foreach (var block in transitions.Forall)
        {
            var scope = TransitionClaimScope(block, transitions, hostName);
            if (block.Where is { } where)
                yield return new WalkRoot(where, scope, Lowered: false);
            foreach (var root in RowRoots(block.Rows, scope, transitionRows: true, transitions.WholeRecord, lowered: false))
                yield return root;
        }
    }

    private static Dictionary<string, string> TransitionClaimScope(
        BoundForall block, BoundTransitions transitions, string hostName)
    {
        ImmutableArray<BoundParameter>? parameters = null;
        if (transitions.Decorating)
        {
            var capabilities = transitions.CapabilitiesInForce.IsDefaultOrEmpty
                ? transitions.Capabilities
                : transitions.CapabilitiesInForce;
            BoundLentTransition? found = null;
            foreach (var row in block.Rows)
            {
                if (row.Inputs.Length != 1 || row.CalledTransition is not { } name
                    || UnwrapExpr(row.Inputs[0].Value) is not BoundCall call)
                {
                    continue;
                }
                var lent = MatchTransition(
                    transitions.Lent, name, call, capabilities.Length,
                    static t => t.Name, static t => 1 + t.Parameters.Length);
                if (lent is null || (found is not null && !ReferenceEquals(found, lent)))
                {
                    found = null;
                    break;
                }
                found = lent;
            }
            if (found is not null)
                parameters = found.BoundParameters;
        }
        else
        {
            BoundTransitionEntry? found = null;
            foreach (var row in block.Rows)
            {
                if (row.Inputs.Length != 1 || row.CalledTransition is not { } name
                    || UnwrapExpr(row.Inputs[0].Value) is not BoundCall call)
                {
                    continue;
                }
                var entry = MatchTransition(
                    transitions.Entries, name, call, transitions.Capabilities.Length,
                    static e => e.Name, static e => (e.IsCreation ? 0 : 1) + e.Parameters.Length);
                if (entry is null || (found is not null && !ReferenceEquals(found, entry)))
                {
                    found = null;
                    break;
                }
                found = entry;
            }
            if (found is not null)
                parameters = found.Parameters;
        }

        var scope = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var binding in block.Bindings)
        {
            BoundParameter? matching = null;
            if (parameters is { } paramList)
            {
                foreach (var p in paramList)
                {
                    if (string.Equals(p.Name, binding.Name, StringComparison.Ordinal))
                    {
                        matching = p;
                        break;
                    }
                }
            }
            var declared = binding.WrittenType?.Head
                ?? matching?.Type.Head
                ?? (string.Equals(binding.Name, TransitionClaims.StateBinding, StringComparison.Ordinal) ? hostName : null);
            scope[binding.Name] = declared ?? "";
        }
        return scope;
    }

    private static T? MatchTransition<T>(
        ImmutableArray<T> candidates,
        string name,
        BoundCall call,
        int capabilityCount,
        Func<T, string> nameOf,
        Func<T, int> leastOf) where T : class
    {
        var named = new List<T>();
        foreach (var candidate in candidates)
            if (string.Equals(nameOf(candidate), name, StringComparison.Ordinal))
                named.Add(candidate);
        if (named.Count <= 1)
            return named.Count == 1 ? named[0] : null;

        var positional = 0;
        foreach (var argument in call.Arguments)
            if (UnwrapExpr(argument) is not BoundFieldInit)
                positional++;

        var exact = named.FindAll(c => leastOf(c) == positional);
        if (exact.Count > 0)
            return exact.Count == 1 ? exact[0] : null;
        var withCapabilities = named.FindAll(c =>
            positional > leastOf(c) && positional <= leastOf(c) + capabilityCount);
        return withCapabilities.Count == 1 ? withCapabilities[0] : null;
    }

    private static WrittenType Spelled(BoundTypeRef type) => type.WrittenType;

    private static IEnumerable<WalkRoot> NonClaimRoots(BoundModule hir)
    {
        foreach (var (tag, attribute) in hir.DeclarationTags)
            foreach (var argument in tag.Arguments)
                yield return new WalkRoot(argument.Value, EmptyScope, Lowered: attribute);
        foreach (var decl in hir.TargetDeclarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                {
                    var scope = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var p in fn.Parameters)
                        scope[p.Name] = p.Type.Head;
                    foreach (var capability in fn.Capabilities)
                        if (Capabilities.DeclaredType(capability) is { } capType)
                            scope[capability] = capType.Head;
                    if (fn.Body is { } body)
                        yield return new WalkRoot(body, scope);
                    foreach (var check in fn.Checks)
                    {
                        yield return new WalkRoot(check.Condition, scope);
                        yield return new WalkRoot(check.Rejects, scope);
                    }
                    foreach (var verify in fn.Verify)
                        foreach (var root in RowRoots(verify.Rows, EmptyScope, transitionRows: false, wholeRecord: false, lowered: true))
                            yield return root;
                    break;
                }

                case BoundRecordDecl record:
                {
                    var fieldScope = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var field in record.Fields)
                        fieldScope[field.Name] = field.Type.Head;
                    foreach (var check in record.Checks)
                    {
                        yield return new WalkRoot(check.Condition, fieldScope);
                        yield return new WalkRoot(check.Rejects, fieldScope);
                    }
                    if (record.Transitions is { } transitions)
                        foreach (var root in TransitionNonClaimRoots(transitions, fieldScope))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return new WalkRoot(field.Value, EmptyScope);
                    break;
                }

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionNonClaimRoots(unionTransitions, EmptyScope))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                {
                    var aliasScope = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["value"] = alias.Base.Head,
                    };
                    foreach (var check in alias.Checks)
                    {
                        yield return new WalkRoot(check.Condition, aliasScope);
                        yield return new WalkRoot(check.Rejects, aliasScope);
                    }
                    foreach (var verify in alias.Verify)
                        foreach (var root in RowRoots(verify.Rows, EmptyScope, transitionRows: false, wholeRecord: false, lowered: true))
                            yield return root;
                    break;
                }
            }
        }
    }

    private static IEnumerable<WalkRoot> TransitionNonClaimRoots(
        BoundTransitions transitions,
        Dictionary<string, string> fieldScope)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return new WalkRoot(field.Value, EmptyScope);

        var capabilities = transitions.CapabilitiesInForce.Length > 0
            ? transitions.CapabilitiesInForce
            : transitions.Capabilities;

        var coveredClauses = new HashSet<BoundNode>(SameSyntax.Instance);
        if (transitions.Decorating && transitions.Lent.Length > 0)
        {
            foreach (var lent in transitions.Lent)
            {
                if (lent.Clauses is not { } clauses)
                    continue;
                coveredClauses.Add(clauses);
                var scope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                foreach (var p in lent.BoundParameters)
                    scope[p.Name] = p.Type.Head;
                foreach (var capability in capabilities)
                    if (Capabilities.DeclaredType(capability) is { } capType)
                        scope[capability] = capType.Head;
                foreach (var node in ArrowRoots(clauses))
                    yield return new WalkRoot(node, scope);
            }
        }

        foreach (var entry in transitions.Entries)
        {
            var scope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
            foreach (var p in entry.Parameters)
                scope[p.Name] = p.Type.Head;
            foreach (var capability in capabilities)
                if (Capabilities.DeclaredType(capability) is { } capType)
                    scope[capability] = capType.Head;

            foreach (var arrow in entry.Arrows)
                foreach (var node in ArrowRoots(arrow))
                    yield return new WalkRoot(node, scope);
            if (entry.Clauses is { } clauses && !coveredClauses.Contains(clauses))
                foreach (var node in ArrowRoots(clauses))
                    yield return new WalkRoot(node, scope);
            if (entry.OtherwiseRejects is { } otherwise)
                yield return new WalkRoot(otherwise, scope);
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                var scope = new Dictionary<string, string>(fieldScope, StringComparer.Ordinal);
                if (fact.Binding is { } binding)
                    scope[binding] = group.Union.Head;
                foreach (var arrow in fact.Arrows)
                    foreach (var node in ArrowRoots(arrow))
                        yield return new WalkRoot(node, scope);
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return new WalkRoot(otherwise, scope);
            }
        }

        foreach (var verify in transitions.Verify)
            foreach (var root in RowRoots(verify.Rows, EmptyScope, transitionRows: true, transitions.WholeRecord, lowered: true))
                yield return root;
    }

    private static IEnumerable<BoundNode> ArrowRoots(BoundTransitionArrow arrow)
    {
        if (arrow.Guard is { } guard)
            yield return guard;
        foreach (var check in arrow.Checks)
        {
            yield return check.Condition;
            yield return check.Rejects;
        }
        if (!arrow.Inherited && arrow.Target is { } target)
            yield return target;
        foreach (var value in arrow.WrittenValues) yield return value;
    }

    private static IEnumerable<WalkRoot> RowRoots(
        ImmutableArray<BoundVerifyRow> rows,
        Dictionary<string, string> scope,
        bool transitionRows,
        bool wholeRecord,
        bool lowered)
    {
        foreach (var row in rows)
        {
            var hasHead = transitionRows && row.CalledTransition is not null;
            var fromState = wholeRecord ? TransitionFacts.FromStateOf(row) : null;
            for (var i = 0; i < row.Inputs.Length; i++)
            {
                var input = row.Inputs[i];
                if (fromState is not null && ReferenceEquals(input.Value, fromState))
                    continue;
                yield return new WalkRoot(
                    input.Value, scope, Lowered: lowered,
                    PayloadOnly: hasHead && i == 0);
            }

            foreach (var participant in row.Participants)
                yield return new WalkRoot(participant, scope, Lowered: lowered);

            var expected = row.Expectation;
            if (expected.Equality is { } equality)
                yield return new WalkRoot(equality, scope, Lowered: lowered, Expectation: true);
            if (expected.Law is { } law)
                yield return new WalkRoot(law, scope, Lowered: lowered, Expectation: true);
            if (expected.Rejects is { } rejects)
                yield return new WalkRoot(rejects, scope, Lowered: lowered, Expectation: true, PayloadOnly: true);
            if (expected.Emits is { } emits)
                foreach (var emitted in emits)
                    yield return new WalkRoot(emitted, scope, Lowered: lowered, Expectation: true);
            if (expected.PatternItems is { } items)
            {
                foreach (var item in items)
                {
                    if (item.Field is { } field)
                        yield return new WalkRoot(field, scope, Lowered: lowered, Expectation: true);
                    if (item.Predicate is { } predicate)
                        yield return new WalkRoot(predicate, scope, Lowered: lowered, Expectation: true, Predicate: true);
                }
            }
        }
    }

    private static void CheckRowInputs(BoundFunctionDecl func, Context ctx)
    {
        foreach (var block in func.Verify)
            CheckFunctionExamples(block.Rows, func, ctx);
        foreach (var block in func.Forall)
            CheckAssertionInputs(block.Rows, func, ctx with { Surface = Surface.Forall });
    }

    private static void CheckFunctionExamples(ImmutableArray<BoundVerifyRow> rows, BoundFunctionDecl func, Context ctx)
    {
        CheckAssertionInputs(rows, func, ctx);
        foreach (var row in rows)
        {
            if (row.Expectation.Equality is { } expected)
            {
                if (func.ReturnType.AsScopeType is { } returnSlot)
                    TargetExpectedLists(expected, returnSlot, ctx);
                if (row.Expectation.Comparison is "==" or "!=" && func.SuccessType.AsScopeType is { } successSlot)
                    CheckExpectedResults(expected, successSlot, held: false, ctx);
            }
            if (row.Expectation.Rejects is { } rejected)
                CheckRejectedPayload(rejected, ctx);
        }
    }

    private static void CheckExpectedResults(BoundExpr value, ScopeType slot, bool held, Context ctx)
    {
        var analysis = ctx.Analysis;
        if (!held)
        {
            if (ReadType(value, ctx) is { } whole
                && !(slot.Bind(analysis) is { } bound && ModuleAnalysis.SameType(whole, bound)))
            {
                if (LandsAtTheAlias(whole, slot, analysis))
                {
                    if (ListSlotOf(slot, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 })
                        ReportIfOptionPayloadMismatch(value, slot, ctx, null);
                    else
                        ReportIfStoredElementMismatch(value, slot, ctx, null);
                }
                return;
            }
        }
        var unwrapped = UnwrapExpr(value);
        if (IsBranching(unwrapped))
        {
            foreach (var leaf in BranchLeaves(unwrapped))
                CheckExpectedResults(leaf, slot, held: true, ctx);
            return;
        }
        var element = ListElementTarget(slot, ctx);
        switch (unwrapped)
        {
            case BoundList list when element is not null:
                foreach (var item in list.Elements)
                    CheckListedResult(item, element, ctx);
                return;
            case BoundMap { Written: { Head: "Map", Arity: 0 } } map
                when ListSlotOf(slot, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in map.Entries)
                {
                    if (entry.Key is not null)
                        CheckExpectedResults(entry.Key, keyType, held: true, ctx);
                    CheckExpectedResults(entry.Value, entryType, held: true, ctx);
                }
                return;
            case BoundRecord { Written: { Head: "Map", Arity: 0 } } mapRecord
                when ListSlotOf(slot, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in mapRecord.Fields)
                {
                    if (!entry.IsMapEntry) continue;
                    CheckExpectedResults(entry.Key!, keyType, held: true, ctx);
                    CheckExpectedResults(entry.Value, entryType, held: true, ctx);
                }
                return;
            case BoundCall call when element is not null && ElementCallbackBodyOf(call) is { } body:
                CheckExpectedResults(body, element, held: true, ctx);
                return;
            case BoundCall repeat when element is not null && IsListRepeat(repeat):
                CheckExpectedResults(repeat.Arguments[0], element, held: true, ctx);
                return;
            case BoundCall added when element is not null && AddedToList(added) is var (receiver, _):
                if (BranchesBelow(receiver))
                    CheckExpectedResults(receiver, slot, held, ctx);
                return;
            case BoundSome some when OptionPayloadOf(slot, ctx) is { } payload:
                CheckExpectedResults(some.Value, payload, held: true, ctx);
                return;
            case var result when held
                && ListSlotOf(slot, ctx)?.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" or "Result" }:
                ReportIfStoredElementMismatch(result, slot, ctx, null);
                return;
            // The comparison reports a list of one type; a list of several has no type to compare.
            case var result when held
                && !(ValueType(result, ctx) is { } given && ConversionLattice.EqualityAccepts(given, slot.Head)):
                ReportIfSlotMismatch(result, slot, ctx, null);
                return;
        }
    }

    /// <summary>Judges one value of an expected list. The comparison judges a list of one type; a mixed list has no type
    /// to compare, so a value of another declaration is reported here.</summary>
    private static void CheckListedResult(BoundExpr value, ScopeType slot, Context ctx)
    {
        if (slot.Bind(ctx.Analysis) is { } slotType && ReadType(value, ctx) is { } given
            && ConversionLattice.Between(given, slotType, ctx.Analysis) is null
            && ConversionLattice.Judge(given, slotType, ctx.Analysis) is
                { Kind: not ConversionLattice.Misfit.TypeArguments, ValueIsATrait: false } mismatch)
        {
            var (valueName, slotName) = TypeProse.Spellings(given, slotType);
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"A value of type `{valueName}` cannot fill the `{slotName}` slot required here: "
                + $"{TypeProse.Reason(mismatch, "its")}. Pass a value of type `{slotName}`.",
                DiagnosticSeverity.Error,
                UnwrapExpr(value).Location));
            return;
        }
        CheckExpectedResults(value, slot, held: true, ctx);
    }

    private static bool LandsAtTheAlias(BoundType value, ScopeType slot, ModuleAnalysis analysis) =>
        slot.Bind(analysis) is { } bound
        && analysis.ResolveBaseType(bound) is { AliasHops: > 0, Base: var target }
        && ConversionLattice.IsStoredContainer(value, analysis)
        && ConversionLattice.HasNumericComparisonValue(value, analysis)
        && ConversionLattice.ComparisonJoin(value, target, analysis) is { } common
        && ConversionLattice.StoredLands(common, target, analysis);

    private static void CheckRejectedPayload(BoundExpr rejected, Context ctx)
    {
        var analysis = ctx.Analysis;
        switch (UnwrapExpr(rejected))
        {
            case BoundRecord construct
                when (NamedSlots(analysis.ConstructFieldSlots(Spelled(construct.Written)))
                      ?? (construct.Type is { } owner
                          ? NamedSlots(analysis.VariantDomainOf(owner, analysis.VariantInjectionScope())
                              ?.PayloadOf(TailOf(construct.Written.Head)))
                          : null)) is { } fields:
                foreach (var assignment in construct.Fields)
                {
                    if (assignment.Path.Length == 1
                        && fields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { Name: { } fieldName, Type: { } fieldType }
                        && !NamesAVariantOfTheSlot(assignment.Value, fieldType, analysis))
                    {
                        CheckPayloadValue(
                            assignment.Value, fieldType, ctx, $"field '{fieldName}' of '{construct.Written.Head}'");
                    }
                }
                break;
            case BoundCall call:
            {
                var callee = UnwrapExpr(call.Callee);
                if ((BoundModule.SymbolOf(callee) ?? call.Target) is BoundVariantSymbol variant
                    && analysis.VariantDomainOf(variant.Owner, analysis.VariantInjectionScope())?.PayloadOf(variant.Name)
                        is { } payload
                    && payload.Count == call.Arguments.Length)
                {
                    for (var i = 0; i < payload.Count; i++)
                        if (!NamesAVariantOfTheSlot(call.Arguments[i], payload[i].Type, analysis))
                            CheckPayloadValue(
                                call.Arguments[i], payload[i].Type, ctx,
                                $"field '{payload[i].Name}' of '{callee.Spelling}'");
                }
                break;
            }
        }
    }

    private static string TailOf(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(dot + 1);
    }

    private static List<(VariantField Field, ScopeType Type)>? WrittenSlots(IReadOnlyList<VariantField>? fields) =>
        fields?.Select(field => (field, ScopeType.Of(field.Type))).ToList();

    private static List<(string Name, ScopeType Type)>? NamedSlots(IReadOnlyList<VariantField>? fields) =>
        fields?.Select(field => (field.Name, ScopeType.Of(field.Type))).ToList();

    private static List<(string Name, ScopeType Type)>? NamedSlots(IReadOnlyList<(VariantField Field, ScopeType Type)>? fields) =>
        fields?.Select(field => (field.Field.Name, field.Type)).ToList();

    private static List<(string Name, ScopeType Type)> NamedSlots(ImmutableArray<BoundField> fields)
    {
        var result = new List<(string Name, ScopeType Type)>(fields.Length);
        foreach (var field in fields)
            if (field.Type.AsScopeType is { } slot)
                result.Add((field.Name, slot));
        return result;
    }

    private static BoundType? Bind(ScopeType type, Context ctx) =>
        type.Bind(ctx.Analysis);

    private static void CheckPayloadValue(BoundExpr value, ScopeType field, Context ctx, string source)
    {
        if (IsBranching(UnwrapExpr(value)))
            CheckValue(value, field, ctx, source);
        else
            ReportIfKindsDiffer(value, field, ctx, source);
    }

    private static bool NamesAVariantOfTheSlot(BoundExpr value, ScopeType slot, ModuleAnalysis analysis) =>
        TypeChecker.BareVariantSpelling(value) is { } name
        && slot.Bind(analysis) is { } slotType
        && analysis.VariantDomainOf(slotType, analysis.VariantInjectionScope())?.Declares(name) == true;

    private static IEnumerable<(BoundExpr Value, ScopeType Declared, RowSlot Slot)> DeclaredRowSlots(
        BoundVerifyRow row, Context ctx)
    {
        foreach (var slot in ctx.Analysis.Facts.RowSlotsOf(row.Syntax))
        {
            if (slot.Declared is null)
                continue;
            var value = ctx.Hir.Expression(slot.Input) ?? ctx.Hir.Bind(slot.Input);
            yield return (value, slot.Declared, slot);
        }
    }

    private static void CheckAssertionInputs(
        ImmutableArray<BoundVerifyRow> rows, BoundFunctionDecl func, Context ctx)
    {
        foreach (var row in rows)
            foreach (var slot in DeclaredRowSlots(row, ctx))
                CheckValue(slot.Value, slot.Declared, ctx, slot.Slot.SourceIn($"function '{func.Name}'"));
    }

    private sealed class ByReference : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByReference Instance = new();
        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(SyntaxNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private sealed record Context(
        BoundModule Hir,
        SymbolTable Symbols,
        ModuleAnalysis Analysis,
        IReadOnlyDictionary<string, ParsedModule> ModuleLookup,
        string ConsumingModule,
        HashSet<BoundNode> NotCalls,
        List<Diagnostic> Diagnostics)
    {
        public Surface Surface { get; init; } = Surface.Executable;

        public bool Lowered { get; init; } = true;

        public bool IsForeignContext { get; init; }

        public List<Diagnostic> AfterTyping { get; } = [];

        public HashSet<BoundNode> BuiltTargets { get; } = new(SameSyntax.Instance);

        public VisibleAliases VisibleAliases { get; init; }

        public MemberTypeScope TypeScope { get; } = new(ModuleLookup, ConsumingModule);

        public IReadOnlyDictionary<string, string> RootScope { get; init; } = EmptyScope;

        public Dictionary<SyntaxNode, Scopes> RetypedScopes { get; } = new(ByReference.Instance);

        public Dictionary<BoundScope, Dictionary<string, string>> ScopeNameCache { get; } = new();

        public HashSet<BoundNode> DirectListTargets { get; } = new(SameSyntax.Instance);

        public HashSet<BoundNode> TargetedElementCallbacks { get; } = new(SameSyntax.Instance);

        public HashSet<SyntaxNode> DisagreeingBranches { get; } = new(ByReference.Instance);

        public HashSet<BoundNode> SlottedValues { get; } = new(SameSyntax.Instance);

        public HashSet<BoundNode> InferredLetValues { get; init; } = new(SameSyntax.Instance);

        public Dictionary<BoundNode, BoundExpr> InferredLetLeaves { get; init; } = new(SameSyntax.Instance);

        public HashSet<BoundNode> CheckedLets { get; } = new(SameSyntax.Instance);

        public HashSet<BoundNode> FoldSeeds { get; } = new(SameSyntax.Instance);

        public HashSet<BoundNode> TargetedFoldSeeds { get; } = new(SameSyntax.Instance);

        public Dictionary<BoundNode, bool> UntypedNones { get; } = new(SameSyntax.Instance);

        public Dictionary<BoundNode, ScopeType> ListSlotOfFold { get; } = new(SameSyntax.Instance);

        public Dictionary<string, string> ScopeNamesOf(BoundScope scope)
        {
            if (ScopeNameCache.TryGetValue(scope, out var cached))
                return cached;
            var names = new Dictionary<string, string>(scope.Types.Count + scope.BoundTypes.Count, StringComparer.Ordinal);
            foreach (var pair in scope.Types)
                names[pair.Key] = pair.Value.Head;
            foreach (var pair in scope.BoundTypes)
                if (!names.ContainsKey(pair.Key))
                    names[pair.Key] = pair.Value.Name.Head;
            ScopeNameCache[scope] = names;
            return names;
        }
    }

    private static (HashSet<BoundNode> Values, Dictionary<BoundNode, BoundExpr> Leaves) UnannotatedLetValues(BoundModule hir)
    {
        var values = new HashSet<BoundNode>(SameSyntax.Instance);
        var leaves = new Dictionary<BoundNode, BoundExpr>(SameSyntax.Instance);
        foreach (var node in hir.TargetNodes())
        {
            if (node is BoundLet { Annotation: null } let)
            {
                var unwrapped = UnwrapExpr(let.Value);
                values.Add(unwrapped);
                foreach (var leaf in ListLeavesOf(unwrapped))
                    leaves[leaf] = unwrapped;
            }
        }
        return (values, leaves);
    }

    private static void WalkReturns(BoundBlock block, ScopeType returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var stmt in block.Statements)
        {
            switch (stmt)
            {
                case BoundReturn ret:
                    CheckValue(ret.Value, returnType, ctx);
                    break;

                case BoundLet { Annotation: { } annotation } let:
                    ctx.CheckedLets.Add(let);
                    if (annotation.AsScopeType is { } annotationSlot)
                        CheckValue(let.Value, annotationSlot, ctx);
                    break;

                case BoundIf ifs:
                    WalkReturns(ifs.Then, returnType, isReturnPosition, ctx);
                    if (ifs.Else is { } elseBlock)
                        WalkReturns(elseBlock, returnType, isReturnPosition, ctx);
                    break;

                case BoundExpressionStatement { Expression: var expr }
                    when UnwrapExpr(expr) is BoundMatch match
                         && BodyFlow.IsStatementShaped(match):
                    WalkMatchReturns(match, returnType, isReturnPosition: true, ctx);
                    break;
            }
        }

        if (block.Result is null)
            return;

        if (isReturnPosition)
            CheckValue(block.Result, returnType, ctx);
    }

    private static void WalkMatchReturns(BoundMatch match, ScopeType returnType, bool isReturnPosition, Context ctx)
    {
        foreach (var arm in match.Arms)
        {
            switch (HirBinder.Unwrap(arm.Body))
            {
                case BoundBlock { Form: BoundBlockForm.Block } armBlock:
                    WalkReturns(armBlock, returnType, isReturnPosition, ctx);
                    break;
                case BoundBlock { Form: BoundBlockForm.Statement, Statements: [BoundReturn ret] }:
                    CheckValue(ret.Value, returnType, ctx);
                    break;
                default:
                    if (isReturnPosition)
                        CheckValue(arm.Body, returnType, ctx);
                    break;
            }
        }
    }

    private static void CheckValue(BoundExpr value, ScopeType requiredType, Context ctx, string? source = null)
    {
        var node = UnwrapExpr(value);
        ctx.SlottedValues.Add(node);
        var analysis = ctx.Analysis;
        if (analysis.Facts.JoinAt(node.Syntax)?.RefusedSiblings == true) return;
        var slot = analysis.Facts.MisfitSlotAt(node.Syntax) ?? analysis.Facts.SlotAt(node.Syntax) ?? requiredType.Bind(analysis);
        if (slot is not null && node.Type is { } actual
            && ConversionLattice.Siblings(actual, slot, analysis) is not null)
            return;

        if (IsBranching(node))
        {
            foreach (var leaf in BranchLeaves(node))
                CheckValue(leaf, requiredType, ctx, source);
            return;
        }
        switch (node)
        {
            case BoundList list when ListElementTarget(requiredType, ctx) is { } elementType:
                ctx.DirectListTargets.Add(list);
                foreach (var element in list.Elements)
                    CheckValue(element, elementType, ctx, source);
                return;
            case BoundMap { Written: { Head: "Map", Arity: 0 } } map
                when ListSlotOf(requiredType, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in map.Entries)
                {
                    if (entry.Key is not null)
                        CheckValue(entry.Key, keyType, ctx, source);
                    CheckValue(entry.Value, entryType, ctx, source);
                }
                return;
            case BoundRecord { Written: { Head: "Map", Arity: 0 } } mapRecord
                when ListSlotOf(requiredType, ctx) is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [var keyType, var entryType] }:
                foreach (var entry in mapRecord.Fields)
                {
                    if (!entry.IsMapEntry) continue;
                    CheckValue(entry.Key!, keyType, ctx, source);
                    CheckValue(entry.Value, entryType, ctx, source);
                }
                return;
            case BoundCall map when ElementCallbackBodyOf(map) is { } body
                                    && ListElementTarget(requiredType, ctx) is { } mappedElement
                                    && (IsTargetTypedBody(body)
                                        || ListElementTarget(mappedElement, ctx) is not null
                                        || IsOptionSlot(mappedElement, ctx)):
                ctx.TargetedElementCallbacks.Add(map);
                CheckValue(body, mappedElement, ctx, source);
                return;
            case BoundCall repeat when IsListRepeat(repeat)
                                       && ListElementTarget(requiredType, ctx) is { } repeatedElement:
                CheckValue(repeat.Arguments[0], repeatedElement, ctx, source);
                return;
            case BoundCall added when AddedToList(added) is var (receiver, item)
                                      && ListElementTarget(requiredType, ctx) is { } addedElement:
                CheckValue(receiver, requiredType, ctx, source);
                CheckValue(item, addedElement, ctx, source);
                return;
            case BoundCall noneFold when FoldSeedOf(noneFold) is { } noneSeed && IsOptionSlot(requiredType, ctx)
                                         && BranchLeaves(noneSeed).All(IsNone):
                foreach (var leaf in BranchLeaves(noneSeed))
                    ctx.TargetedFoldSeeds.Add(UnwrapExpr(leaf));
                if (requiredType.Bind(analysis) is { } optionSlot && noneFold.View is CallExpressionSyntax noneFoldSyntax)
                    analysis.PublishFoldSlot(noneFoldSyntax, optionSlot);
                ctx.ListSlotOfFold[noneFold] = requiredType;
                if (RetypeFoldCallback(noneFold, ctx) is { } noneStep)
                    CheckValue(noneStep, requiredType, ctx, source);
                return;
            case BoundCall fold when FoldSeedOf(fold) is { } seed && SeedTakesTheSlot(seed):
                if (ListElementTarget(requiredType, ctx) is not null)
                {
                    ctx.ListSlotOfFold[fold] = requiredType;
                    var step = RetypeFoldCallback(fold, ctx);
                    foreach (var leaf in ListLeavesOf(seed))
                        ctx.TargetedFoldSeeds.Add(leaf);
                    CheckValue(seed, requiredType, ctx, source);
                    if (step is not null && ListElementTarget(requiredType, ctx) is { } stepElement)
                    {
                        foreach (var result in BranchLeaves(step))
                        {
                            for (var added = UnwrapExpr(result);
                                 added is BoundCall { Arguments: [var item] } addCall
                                 && UnwrapExpr(addCall.Callee).WrittenMemberAccess is (var receiver, "add");
                                 added = UnwrapExpr(receiver))
                            {
                                analysis.PublishFoldStepItem(item.Syntax);
                                CheckValue(item, stepElement, ctx, source);
                            }
                        }
                    }
                    return;
                }
                if (!ReportIfNarrowing(fold, requiredType, ctx, source))
                    ReportIfSlotMismatch(fold, requiredType, ctx, source);
                return;
            case BoundSome some when OptionPayloadOf(requiredType, ctx) is { } containerPayload
                                     && (ListElementTarget(containerPayload, ctx) is not null
                                         || IsOptionSlot(containerPayload, ctx)
                                         || IsBytesSlot(containerPayload, ctx)
                                         || containerPayload.Bind(analysis) is { } bound
                                             && analysis.DeclarationOf(bound)?.Declaration is UnionDeclarationSyntax { TypeCases.Count: > 0 }
                                         || IsBranching(UnwrapExpr(some.Value))):
                CheckValue(some.Value, containerPayload, ctx, source);
                return;
            case var unwrapped:
                CheckSlotValue(unwrapped, requiredType, ctx, source);
                return;
        }
    }

    private static void CheckSlotValue(BoundExpr unwrapped, ScopeType requiredType, Context ctx, string? source)
    {
        if (requiredType.Bind(ctx.Analysis) is { } named && ReadType(unwrapped, ctx) is { } given
            && ConversionLattice.ParameterClash(given, named, ctx.Analysis) is { } parameter)
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"A value of type `{given.Name.Format()}` cannot fill the `{named.Name.Format()}` slot required "
                + (source is null ? "here" : $"here by {source}")
                + $": `{parameter.Name.Format()}` is a type parameter, and no other type converts to it. "
                + $"Pass a value of type `{named.Name.Format()}`.",
                DiagnosticSeverity.Error,
                unwrapped.Location));
            return;
        }
        var literalRange = new List<Diagnostic>();
        if (requiredType.Bind(ctx.Analysis) is { } target)
            IntegerRangeAnalyzer.CheckSlotLiterals(unwrapped, target, ctx.Analysis, literalRange);
        ctx.Diagnostics.AddRange(literalRange);
        if (literalRange.Count == 0)
            ReportIfConstantOutsideRange(unwrapped, requiredType, ctx, source);
        ReportIfByteElementOutsideRange(unwrapped, requiredType, ctx, source);
        // Division has its specific exact-conversion remedy.
        if (!ReportIfNarrowing(unwrapped, requiredType, ctx, source))
            ReportIfSlotMismatch(unwrapped, requiredType, ctx, source);
    }

    private static void ReportIfConstantOutsideRange(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        var where = source is null ? "here" : $"here by {source}";
        if (UnwrapExpr(value) is BoundSome some)
        {
            if (UnwrapExpr(some.Value) is BoundSome && OptionPayloadOf(requiredType, ctx) is { } inner)
            {
                ReportIfConstantOutsideRange(some.Value, inner, ctx, source);
                return;
            }
            if (OptionPayloadWidthOf(requiredType, ctx) is not var (payloadWidth, lead))
                return;
            if (IsBranching(UnwrapExpr(some.Value)))
            {
                foreach (var leaf in BranchLeaves(some.Value))
                    ReportConstantOutsideRange(leaf, payloadWidth, lead, leaf, requiredType.Format(), where, ctx);
                return;
            }
            ReportConstantOutsideRange(some.Value, payloadWidth, lead, some, requiredType.Format(), where, ctx);
            return;
        }
        if (WidthOf(requiredType, ctx) is { } width)
            ReportConstantOutsideRange(value, width, HoldsLead(requiredType.Head, width), value, requiredType.Format(), where, ctx);
    }

    private static void ReportIfByteElementOutsideRange(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        if (UnwrapExpr(value) is not BoundList list || !IsBytesSlot(requiredType, ctx))
            return;
        var where = source is null ? "here" : $"here by {source}";
        foreach (var element in list.Elements)
        {
            var unwrapped = UnwrapExpr(element);
            var spelled = unwrapped.Spelling;
            if (FoldByte(unwrapped) is not { } folded)
            {
                if (TypesAsNothing(unwrapped, ctx))
                    continue;
                ctx.Diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
                    $"`{spelled}` cannot be an element of the `{requiredType.Format()}` slot required {where}: "
                    + "an element of a `Bytes` literal is one byte, a constant from 0 to 255. Write a constant "
                    + "in that range, or build the value with `Bytes.FromHex` or `Bytes.FromString`.",
                    DiagnosticSeverity.Error,
                    unwrapped.Location));
                continue;
            }
            if (folded >= 0 && folded <= 255)
                continue;
            var shown = IsByteArithmetic(unwrapped) ? $" (its value is {folded})" : string.Empty;
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
                $"`{spelled}`{shown} cannot be an element of the `{requiredType.Format()}` slot required {where}: "
                + "an element of a `Bytes` literal is one byte, which holds 0 to 255. Write a value in that range.",
                DiagnosticSeverity.Error,
                unwrapped.Location));
        }
    }

    private static System.Numerics.BigInteger? FoldByte(BoundExpr node) => UnwrapExpr(node) switch
    {
        BoundLiteral { Kind: LiteralKind.HexByte, Value: var raw }
            when raw.Length > 2
                 && System.Numerics.BigInteger.TryParse(
                     "0" + raw.Substring(2), System.Globalization.NumberStyles.AllowHexSpecifier,
                     System.Globalization.CultureInfo.InvariantCulture, out var hex)
            => hex,
        BoundUnary { Operator: "-", Operand: var negated } => -FoldByte(negated),
        BoundBinary { Operator: "+" or "-" or "*" } binary
            when FoldByte(binary.Left) is { } left && FoldByte(binary.Right) is { } right
            => binary.Operator switch
            {
                "+" => left + right,
                "-" => left - right,
                _ => left * right,
            },
        var other => FoldWholeNumber(other),
    };

    private static bool TryWholeNumberLiteral(BoundExpr node, out System.Numerics.BigInteger value)
    {
        value = default;
        var unwrapped = UnwrapExpr(node);
        if (unwrapped is BoundUnary { Operator: "-", Operand: var operand }
            && UnwrapExpr(operand) is BoundLiteral literal
            && TryWholeNumberLiteral(literal, out var magnitude))
        {
            value = -magnitude;
            return true;
        }
        if (unwrapped is BoundLiteral { Kind: LiteralKind.HexByte, Value: var hex })
        {
            var hexMagnitude = hex.TrimStart('+', '-');
            if (hexMagnitude.Length < 3 || !hexMagnitude.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                || !System.Numerics.BigInteger.TryParse(
                    "0" + hexMagnitude.Substring(2),
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out value))
                return false;
            if (hex.StartsWith("-", StringComparison.Ordinal)) value = -value;
            return true;
        }
        return unwrapped is BoundLiteral { Kind: LiteralKind.Integer, Value: var raw }
            && System.Numerics.BigInteger.TryParse(
                raw, System.Globalization.NumberStyles.AllowLeadingSign,
                System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private static System.Numerics.BigInteger? FoldWholeNumber(BoundExpr node) =>
        TryWholeNumberLiteral(node, out var literal) ? literal : UnwrapExpr(node) switch
        {
            BoundUnary { Operator: "-", Operand: var negated } => -FoldWholeNumber(negated),
            BoundBinary { Operator: "+" or "-" or "*" } binary
                when FoldWholeNumber(binary.Left) is { } left && FoldWholeNumber(binary.Right) is { } right
                => binary.Operator switch
                {
                    "+" => left + right,
                    "-" => left - right,
                    _ => left * right,
                },
            _ => null,
        };

    private static bool IsWholeNumberArithmetic(BoundExpr node) =>
        FoldWholeNumber(node) is not null
        && UnwrapExpr(node) switch
        {
            BoundBinary => true,
            BoundUnary unary => UnwrapExpr(unary.Operand) is not BoundLiteral,
            _ => false,
        };

    private static bool AllResultsFoldWholeNumber(BoundExpr value) =>
        BranchLeaves(value).All(leaf => FoldWholeNumber(leaf) is not null);

    private static bool IsByteArithmetic(BoundExpr node) =>
        FoldByte(node) is not null
        && UnwrapExpr(node) switch
        {
            BoundBinary => true,
            BoundUnary unary => UnwrapExpr(unary.Operand) is not BoundLiteral,
            _ => false,
        };

    private static bool IsBytesSlot(ScopeType slot, Context ctx)
    {
        if (slot.Arguments.Count != 0)
            return false;
        if (!ctx.VisibleAliases.Shadows(slot.Head))
            return string.Equals(slot.Head, "Bytes", StringComparison.Ordinal);
        return slot.Bind(ctx.Analysis) is { } bound
               && ctx.Analysis.ResolveBaseType(bound)?.Base is
                   { Identity: BoundTypeIdentity.BuiltIn { Name: "Bytes" }, TypeArguments.Count: 0 };
    }

    private static string HoldsLead(string spelled, string width) =>
        string.Equals(spelled, width, StringComparison.Ordinal)
            ? TypeProse.Describe(width)
            : $"`{spelled}` is {TypeProse.Describe(width)}, which";

    private static ScopeType? OptionPayloadOf(ScopeType slot, Context ctx)
    {
        if (slot.Head == "Option" && slot.Arguments is [var payload] && !ctx.VisibleAliases.Shadows("Option"))
            return payload;
        return ctx.VisibleAliases.Shadows(slot.Head)
               && slot.Bind(ctx.Analysis) is { } bound
               && ctx.Analysis.ResolveBaseType(bound)?.Base is
                   { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [{ } payloadType] }
            ? ScopeType.Of(payloadType)
            : null;
    }

    private static (string Width, string Lead)? OptionPayloadWidthOf(ScopeType slot, Context ctx)
    {
        if (slot.Head == "Option" && slot.Arguments is [{ Arguments.Count: 0 } payload] && !ctx.VisibleAliases.Shadows("Option"))
            return WidthOf(payload, ctx) is { } direct ? (direct, HoldsLead(payload.Head, direct)) : null;
        if (!ctx.VisibleAliases.Shadows(slot.Head)
            || slot.Bind(ctx.Analysis) is not { } bound
            || ctx.Analysis.ResolveBaseType(bound)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [{ } payloadType] } option
            || ctx.Analysis.ResolveBaseType(payloadType)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: var width }, TypeArguments.Count: 0 })
        {
            return null;
        }
        return (width, $"`{slot.Head}` is an `{option.Name.Format()}`, and {TypeProse.Describe(width)}");
    }

    private static void ReportIfInferredLetConstantOutsideRange(BoundLet let, Context ctx)
    {
        // Computed-constant execution checks stay separate from VC definedness.
        if (ctx.Surface != Surface.Executable)
            return;
        foreach (var leaf in BranchLeaves(let.Value))
        {
            ReportConstantOutsideRange(
                leaf, "Integer", TypeProse.Describe("Integer"), leaf, "Integer",
                "here by a `let` that states no type, which binds a whole number as an `Integer`", ctx);
        }
    }

    private static void ReportIfUntargetedCallbackConstantOutsideRange(BoundExpr body, Context ctx)
    {
        if (ctx.Surface != Surface.Executable)
            return;
        var leaves = BranchLeaves(body).ToList();
        if (!leaves.All(leaf => FoldWholeNumber(leaf) is not null))
            return;
        foreach (var leaf in leaves)
        {
            ReportConstantOutsideRange(
                leaf, "Integer", TypeProse.Describe("Integer"), leaf, "Integer",
                "here by a `map` callback that no declared list reaches, which gives a whole number as an `Integer`",
                ctx);
        }
    }

    private static void ReportIfConstantOperandPastTheHost(BoundBinary operation, Context ctx)
    {
        if (ctx.Surface != Surface.Executable)
            return;
        var (constant, other) = FoldWholeNumber(UnwrapExpr(operation.Left)) is not null
            ? (operation.Left, operation.Right)
            : (operation.Right, operation.Left);
        var unwrappedConstant = UnwrapExpr(constant);
        if (FoldWholeNumber(unwrappedConstant) is null
            || FoldWholeNumber(UnwrapExpr(other)) is not null)
            return;
        // Plain literals belong to IntegerRangeAnalyzer.
        if (operation.Operator is not ("+" or "-" or "*") && !IsWholeNumberArithmetic(unwrappedConstant))
            return;
        if (ReadType(other, ctx) is not { } otherType
            || ctx.Analysis.ResolveBaseType(otherType)?.Base.Identity is not
                BoundTypeIdentity.BuiltIn { Name: "Integer" and var otherWidth })
        {
            return;
        }
        var beside = $"by `{operation.Operator}` beside {TypeProse.ArticleFor(otherWidth)} `{otherWidth}` operand";
        ReportConstantOutsideRange(
            constant, "Integer", TypeProse.Describe("Integer"), constant, "Integer",
            beside,
            ctx);
    }

    private static void ReportConstantOutsideRange(
        BoundExpr constant, string width, string holdsLead, BoundExpr at, string slotSpelling, string where, Context ctx)
    {
        var unwrappedConstant = UnwrapExpr(constant);
        var unwrappedAt = UnwrapExpr(at);
        if (width == "Integer" && !IsWholeNumberArithmetic(unwrappedConstant))
            return;
        if (FoldWholeNumber(unwrappedConstant) is not { } value || HostRangeOf(width) is not var (lo, hi))
            return;
        if (value >= lo && value <= hi)
            return;
        var spelled = unwrappedAt.Spelling;
        var isArithmetic = IsWholeNumberArithmetic(unwrappedConstant);
        var folded = isArithmetic ? $" (its value is {value})" : string.Empty;
        var remedy = isArithmetic
            ? "Use a `Rational` operand before arithmetic, then choose a destination that represents the result exactly"
            : "Write a value in that range, or use a `Rational` destination";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.WholeNumberConstantOutsideSlotRange,
            $"`{spelled}`{folded} cannot fill the `{slotSpelling}` slot required {where}: {holdsLead} holds {lo} to {hi}. {remedy}.",
            DiagnosticSeverity.Error,
            unwrappedAt.Location));
    }

    private static string? WidthOf(ScopeType width, Context ctx)
    {
        if (width.Arguments.Count != 0)
            return null;
        if (!ctx.VisibleAliases.Shadows(width.Head) && HostRangeOf(width.Head) is not null)
            return width.Head;
        return width.Bind(ctx.Analysis) is { } bound
            && ctx.Analysis.ResolveBaseType(bound)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var baseName }, TypeArguments.Count: 0 }
                ? baseName
                : null;
    }

    private static (System.Numerics.BigInteger Lo, System.Numerics.BigInteger Hi)? HostRangeOf(string width) =>
        Naming.TypeMappingPolicy.TypeMappingPolicyFunctions.CsType(width) switch
        {
            "long" => (long.MinValue, long.MaxValue),
            "decimal" => (new System.Numerics.BigInteger(decimal.MinValue), new System.Numerics.BigInteger(decimal.MaxValue)),
            _ => null,
        };

    private static void TargetExpectedLists(BoundExpr value, ScopeType requiredType, Context ctx)
    {
        foreach (var leaf in BranchLeaves(value))
        {
            if (UnwrapExpr(leaf) is not BoundList list || ListElementTarget(requiredType, ctx) is not { } element)
                continue;
            ctx.DirectListTargets.Add(list);
            foreach (var item in list.Elements)
                TargetExpectedLists(item, element, ctx);
        }
    }

    private static ScopeType? ListElementTarget(ScopeType requiredType, Context ctx)
    {
        var target = ListSlotOf(requiredType, ctx);
        return target is
        {
            Identity: BoundTypeIdentity.BuiltIn { Name: "List" },
            TypeArguments.Count: 1
        }
            ? ScopeType.Of(target.TypeArguments[0])
            : null;
    }

    private static BoundType? ListSlotOf(ScopeType requiredType, Context ctx) =>
        requiredType.Bind(ctx.Analysis) is { } bound
            ? ctx.Analysis.ResolveBaseType(bound)?.Base ?? bound
            : null;

    private static BoundExpr UnwrapExpr(BoundExpr expr)
    {
        while (true)
        {
            expr = HirBinder.Unwrap(expr);
            if (expr is BoundBlock { Form: BoundBlockForm.ExpressionStatement, Statements.IsEmpty: true, Result: { } inner })
                expr = inner;
            else
                return expr;
        }
    }

    private static bool IsBranching(BoundExpr expr) =>
        expr is BoundConditional or BoundMatch or BoundTable or BoundBlock { Form: BoundBlockForm.Block };

    private static bool BranchesBelow(BoundExpr expr)
    {
        var unwrapped = UnwrapExpr(expr);
        if (IsBranching(unwrapped)) return true;
        if (unwrapped is BoundSome some) return BranchesBelow(some.Value);
        if (unwrapped is BoundList list) return list.Elements.Any(BranchesBelow);
        if (AddedToList(unwrapped) is var (receiver, item)) return BranchesBelow(receiver) || BranchesBelow(item);
        if (unwrapped is BoundCall { Arguments: [var repeated, _] } && IsListRepeat(unwrapped))
            return BranchesBelow(repeated);
        if (ElementCallbackBodyOf(unwrapped) is { } body) return BranchesBelow(body);
        return false;
    }

    private static IEnumerable<BoundExpr> BranchLeaves(BoundExpr value)
    {
        var unwrapped = UnwrapExpr(value);
        switch (unwrapped)
        {
            case BoundConditional conditional:
                foreach (var leaf in BranchLeaves(conditional.Then)) yield return leaf;
                foreach (var leaf in BranchLeaves(conditional.Else)) yield return leaf;
                yield break;
            case BoundMatch match:
                foreach (var arm in match.Arms)
                    foreach (var leaf in BranchLeaves(arm.Body))
                        yield return leaf;
                yield break;
            case BoundTable table:
                foreach (var row in table.Rows)
                    foreach (var leaf in BranchLeaves(row.Result))
                        yield return leaf;
                yield break;
            case BoundBlock { Form: BoundBlockForm.Block, Result: { } result }:
                foreach (var leaf in BranchLeaves(result)) yield return leaf;
                yield break;
            case BoundBlock { Form: BoundBlockForm.Block } lambdaBlock when SyntaxBlockReturn.IsLambdaBody(lambdaBlock.View):
                foreach (var returned in BoundLambda.ReturnedValues(lambdaBlock))
                    foreach (var leaf in BranchLeaves(returned))
                        yield return leaf;
                yield break;
            case BoundBlock { Form: BoundBlockForm.Block }:
                yield break;
            default:
                yield return unwrapped;
                yield break;
        }
    }

    private static bool IsListRepeat(BoundExpr expr) =>
        expr is BoundCall { Arguments.Length: 2 } call
        && UnwrapExpr(call.Callee).WrittenPath is ["List", "Repeat"];

    private static (BoundExpr Receiver, BoundExpr Item)? AddedToList(BoundExpr expr) =>
        expr is BoundCall { Arguments: [var item] } call
        && UnwrapExpr(call.Callee).WrittenMemberAccess is (var receiver, "add")
        && BranchLeaves(receiver).Any(BuildsList)
            ? (receiver, item)
            : null;

    private static bool BuildsList(BoundExpr expr) =>
        expr is BoundList || IsListRepeat(expr) || AddedToList(expr) is not null;

    private static void WalkStructureMembers(
        string name,
        ImmutableArray<BoundField> fields,
        ImmutableArray<BoundExample> examples,
        BoundTransitions? transitions,
        Context ctx,
        BoundUnionDecl? hostUnion = null)
    {
        foreach (var field in fields)
        {
            if (field.Default is not { } def)
                continue;
            if (field.Type.AsScopeType is { } fieldType)
                CheckValue(def, fieldType, ctx);
            WalkValueSites(def, ctx);
        }

        var writtenFields = NamedSlots(fields);
        foreach (var example in examples)
        {
            var exampleFields = example.Type is { } spelled && spelled.Head == name
                ? NamedSlots(ctx.Analysis.ConstructFieldSlots(Spelled(spelled))) ?? writtenFields
                : writtenFields;
            foreach (var assignment in example.Fields)
                CheckFieldAssignment(assignment, exampleFields, ctx);
        }

        if (transitions is not null)
        {
            foreach (var seeded in transitions.InitRecord ?? [])
                CheckFieldAssignment(seeded, writtenFields, ctx);
            // A fact's arrows (#744) write the fields as a command's do.
            foreach (var arrow in AllTransitionArrows(transitions))
                foreach (var update in arrow.Updates)
                    CheckFieldAssignment(update, writtenFields, ctx);
            foreach (var arrow in AllTransitionArrows(transitions))
                if (!arrow.Inherited && arrow.Target is { } target)
                    CheckAtItsSlot(target, ctx);
            CheckBuiltStates(transitions, ctx);
            CheckComputedTargets(fields, transitions, ctx, hostUnion);
        }
    }

    private static IEnumerable<BoundTransitionArrow> AllTransitionArrows(BoundTransitions transitions)
    {
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                yield return arrow;
            if (entry.Clauses is { } clauses)
                yield return clauses;
        }
        foreach (var group in transitions.Handles)
            foreach (var fact in group.Facts)
                foreach (var arrow in fact.Arrows)
                    yield return arrow;
    }

    private static void CheckBuiltStates(BoundTransitions transitions, Context ctx)
    {
        var analysis = ctx.Analysis;
        foreach (var arrow in AllTransitionArrows(transitions))
        {
            if (arrow.Inherited || arrow.Target is null || UnwrapExpr(arrow.Target) is not BoundCall call)
                continue;
            var callee = UnwrapExpr(call.Callee);
            if (VariantPayloadSlots(call, ctx) is not { } slots)
                continue;
            ctx.NotCalls.Add(call);
            ctx.BuiltTargets.Add(call);
            var caseParams = CaseTypeParams(call, ctx);
            for (var i = 0; i < call.Arguments.Length && i < slots.Count; i++)
            {
                if (slots[i] is not var (declared, meansTheSame) || UnwrapExpr(call.Arguments[i]).WrittenName == "self")
                    continue;
                ScopeType slot = declared;
                if (NamesAny(declared, caseParams))
                {
                    CheckPayloadLiterals(call.Arguments[i], ctx);
                    if (InstantiatedFieldSlot(call.Arguments[i], declared, caseParams, call.Type, ctx) is not { } instantiated)
                        continue;
                    slot = instantiated;
                }
                CheckDeclaredSlot(call.Arguments[i], slot, meansTheSame, ctx,
                    $"payload {i + 1} of {DescribeCallee(callee, "variant")}");
            }
        }
    }

    private static void CheckComputedTargets(
        ImmutableArray<BoundField> fields, BoundTransitions transitions, Context ctx, BoundUnionDecl? hostUnion)
    {
        List<(string CaseName, ScopeType Slot, string Head)> cases;
        bool local;
        if (hostUnion is not null)
        {
            if (!hostUnion.TypeParameters.IsEmpty || hostUnion.TypeCases.IsEmpty)
                return;
            cases = new List<(string, ScopeType, string)>(hostUnion.TypeCases.Length);
            foreach (var typeCase in hostUnion.TypeCases)
                if (typeCase.AsScopeType is { } slot)
                    cases.Add((typeCase.CaseName, slot, typeCase.Head));
            local = true;
        }
        else
        {
            var stateUnion = transitions.TargetField is { } governed
                && fields.FirstOrDefault(f => f.Name == governed) is { } field
                && ctx.Symbols.ResolveType(field.Type.Head)?.Syntax is UnionDeclarationSyntax held
                    ? held
                    : null;
            if (stateUnion is not { TypeParams.Count: 0, TypeCases.Count: > 0 })
                return;
            cases = stateUnion.TypeCases.Select(t => (UnionCases.NameOf(t), ScopeType.Of(t), t.Name ?? "")).ToList();
            local = ctx.Hir.Declarations.Any(declaration => ReferenceEquals(declaration.Syntax, stateUnion.Node));
        }
        var entered = TransitionTargets.EnteredBy(ctx.Hir);
        foreach (var arrow in AllTransitionArrows(transitions))
        {
            if (arrow.Inherited || arrow.Target is not { } target || entered(target) is not { } entersCase)
                continue;
            var matched = cases.FirstOrDefault(c => c.CaseName == entersCase);
            if (matched.Slot is null || (!local && !SymbolTable.IsBuiltInTypeName(matched.Head)))
                continue;
            CheckValue(target, matched.Slot, ctx);
        }
    }

    private static void CheckFieldAssignment(
        BoundFieldInit assignment, IReadOnlyList<(string Name, ScopeType Type)> fields, Context ctx)
    {
        if (assignment.Path.Length == 1 &&
            fields.FirstOrDefault(f => f.Name == assignment.Path[0]).Type is { } field)
        {
            CheckValue(assignment.Value, field, ctx);
        }
        else if (assignment.Path.Length > 1)
        {
            CheckAtItsSlot(assignment.Value, ctx);
        }
    }

    /// <summary>Judges <paramref name="value"/> at the slot that the typing read for it.</summary>
    private static void CheckAtItsSlot(BoundExpr value, Context ctx, string? source = null)
    {
        if (ctx.Analysis.Facts.ComparisonSlotAt(UnwrapExpr(value).Syntax) is { } slot)
            CheckValue(value, slot, ctx, source);
    }

    private static void WalkValueSites(BoundNode node, Context ctx)
    {
        if (node is not (BoundConversion or BoundLanding or BoundPresentRead))
        {
            CheckValueSite(node, ctx);
            if (node is BoundMemberAccess && node.WrittenPath is not null)
                return;
        }
        foreach (var child in HirWalk.EvaluatedChildren(node))
            WalkValueSites(child, ctx);
    }

    private static void CheckValueSite(BoundNode node, Context ctx)
    {
        if (node is BoundCall foldCall && FoldSeedOf(foldCall) is { } foldSeed)
        {
            foreach (var leaf in ListLeavesOf(foldSeed))
                ctx.FoldSeeds.Add(leaf);
            RecordIfUntypedNone(foldSeed, seed: true, ctx);
        }
        if (node is BoundLet { Annotation: null, Value: var noneValue })
            RecordIfUntypedNone(noneValue, seed: false, ctx);
        if (node is BoundLet { Annotation: { } letType } annotatedLet && ctx.CheckedLets.Add(annotatedLet)
            && letType.AsScopeType is { } letSlot)
            CheckValue(annotatedLet.Value, letSlot, ctx);
        if (node is BoundLet { Annotation: null } inferredLet)
            ReportIfInferredLetConstantOutsideRange(inferredLet, ctx);
        if (node is BoundLet { Annotation: null } pinnedLet
            && ctx.Analysis.Facts.PinOf(pinnedLet.Syntax) is { } pin
            && ctx.CheckedLets.Add(pinnedLet))
        {
            CheckValue(pinnedLet.Value, pin, ctx, "the use that types it");
        }
        if (node is BoundCall steppedFold && FoldSeedOf(steppedFold) is { } stepSeed
            && !BranchLeaves(stepSeed).All(IsNone)
            && steppedFold.Arguments.Length > 0
            && UnwrapExpr(steppedFold.Arguments[steppedFold.Arguments.Length - 1]) is BoundLambda { Parameters.Length: 2, Body: var step }
            && (EffectiveAccumulator(steppedFold, ctx) ?? steppedFold.Type) is { } accumulator)
        {
            foreach (var result in BranchLeaves(step))
                if (result.Type is { } stepType
                    && (ConversionLattice.IsStoredContainer(stepType, ctx.Analysis) || MapEntry.Is(stepType)))
                    CheckValue(result, accumulator, ctx);
        }
        if (node is BoundCall untargetedMap && !ctx.TargetedElementCallbacks.Contains(untargetedMap)
            && ConstantCallbackOf(untargetedMap) is { } untargetedBody)
        {
            ReportIfUntargetedCallbackConstantOutsideRange(untargetedBody, ctx);
        }
        ReportIfUntargetedBranchesDisagree(node, ctx);
        if (node is BoundBinary operation)
            ReportIfConstantOperandPastTheHost(operation, ctx);
        switch (node)
        {
            case BoundExpr none when ctx.UntypedNones.TryGetValue(none, out var isSeed) && !ctx.TargetedFoldSeeds.Contains(none):
                ReportUntypedNone(none, isSeed, ctx);
                break;
            case BoundList list when !ctx.DirectListTargets.Contains(list):
                if (list.Elements.Length == 0)
                    ReportUntypedEmptyList(list, ctx);
                else
                    ReportUntargetedListConflict(list, ctx);
                break;
            case BoundWith with
                when TypeNameOf(with.Base, ctx) is { } baseName
                     && FieldsOf(baseName, ctx) is { } withFields:
            {
                foreach (var assignment in with.Updates.OfType<BoundFieldInit>())
                {
                    if (assignment.Path.Length > 1)
                        CheckAtItsSlot(assignment.Value, ctx);
                    else if (assignment.Path.Length == 1
                             && withFields.FirstOrDefault(f => f.Name == assignment.Path[0]) is { Name: { } fieldName, Type: { } fieldType })
                    {
                        var fieldSlot = ScopeType.Of(fieldType);
                        if (InstantiatedFieldSlot(assignment.Value, fieldSlot, TypeParamsOf(ctx.Symbols.ResolveType(baseName)?.Syntax),
                                UnwrapExpr(with.Base).Type, ctx) is { } instantiated)
                            CheckValue(assignment.Value, instantiated, ctx, $"field '{fieldName}' of '{baseName}'");
                        else
                            CheckDeclaredSlot(assignment.Value, fieldSlot,
                                ctx.TypeScope.MemberTypeMeansTheSame(baseName, fieldType.Name ?? ""), ctx,
                                $"field '{fieldName}' of '{baseName}'");
                    }
                }
                break;
            }
            case BoundIndexedFieldUpdate indexed:
                foreach (var segment in indexed.Segments)
                    if (segment.Index is { } index)
                        CheckAtItsSlot(index, ctx);
                CheckAtItsSlot(indexed.Value, ctx);
                break;
            case BoundMap { Written: { Head: "Map", Arity: 2 } } map:
                foreach (var entry in map.Entries)
                {
                    if (entry.Key is not null)
                        CheckStoredContainerAtBoundSlot(entry.Key, ctx);
                    CheckStoredContainerAtBoundSlot(entry.Value, ctx);
                }
                break;
            case BoundRecord { Written: { Head: "Map", Arity: 2 } } mapRecord:
                foreach (var entry in mapRecord.Fields)
                {
                    if (!entry.IsMapEntry) continue;
                    CheckStoredContainerAtBoundSlot(entry.Key!, ctx);
                    CheckStoredContainerAtBoundSlot(entry.Value, ctx);
                }
                break;
            case BoundRecord { Bare: true } bare:
                foreach (var assignment in bare.Fields)
                    if (!assignment.IsMapEntry)
                        CheckAtItsSlot(assignment.Value, ctx, bare.Type is { } built
                            ? $"field '{string.Join(".", assignment.Path)}' of '{built.Name.Format()}'"
                            : null);
                break;
            case BoundRecord construct:
            {
                var typeName = construct.Written.Head;
                var writtenType = Spelled(construct.Written);
                var resolvedConstruct = ctx.Analysis.ConstructType(writtenType);
                var constructDeclaration = resolvedConstruct is null
                    ? null
                    : ctx.Analysis.DeclarationOf(resolvedConstruct);
                var declFields = ctx.Analysis.ConstructFieldSlots(writtenType);
                string? caseOwner = null;
                var errorCase = false;
                var literalsOnly = false;
                if (declFields is null
                    && construct.Type is { } built
                    && ctx.Analysis.DeclarationOf(built)?.Declaration is (UnionDeclarationSyntax or ErrorDeclarationSyntax) and var builtDeclaration
                    && ctx.Analysis.VariantDomainOf(built, ctx.Analysis.VariantInjectionScope())?.PayloadOf(TailOf(typeName)) is { } payload)
                {
                    declFields = WrittenSlots(payload);
                    caseOwner = built.Name.Head;
                    errorCase = builtDeclaration is ErrorDeclarationSyntax;
                    literalsOnly = built.TypeArguments.Count > 0;
                }
                var fieldOwner = constructDeclaration?.Declaration switch
                {
                    ShapeDeclarationSyntax shape => shape.Name ?? typeName,
                    EntityDeclarationSyntax entity => entity.Name ?? typeName,
                    _ when caseOwner is not null => caseOwner,
                    _ when declFields is not null && typeName.IndexOf('.') >= 0 =>
                        typeName.Split('.')[0],
                    _ => typeName,
                };
                var caseParams = construct.Type is { } instance
                    ? CaseTypeParams(instance, ctx.Analysis)
                    : [];
                if (declFields is not null)
                {
                    foreach (var assignment in construct.Fields)
                    {
                        if (assignment.Path.Length != 1)
                            continue;
                        if (declFields.FirstOrDefault(f => f.Field.Name == assignment.Path[0])
                            is not { Field: { } field, Type: var fieldType })
                            continue;
                        if (literalsOnly || NamesAny(fieldType, caseParams))
                            CheckPayloadLiterals(assignment.Value, ctx);
                        if (literalsOnly)
                            continue;
                        if (InstantiatedFieldSlot(assignment.Value, fieldType, TypeParamsOf(constructDeclaration?.Declaration),
                                construct.Type, ctx) is { } instantiated)
                        {
                            CheckValue(assignment.Value, instantiated, ctx, $"field '{field.Name}' of '{fieldOwner}'");
                            continue;
                        }
                        var meansTheSame = ctx.TypeScope.MemberTypeMeansTheSame(fieldOwner, fieldType.Head);
                        if (!(errorCase && meansTheSame))
                            CheckDeclaredSlot(assignment.Value, fieldType, meansTheSame, ctx,
                                $"field '{field.Name}' of '{fieldOwner}'");
                    }
                }
                break;
            }

            case BoundCall bytesCall
                when !ctx.NotCalls.Contains(bytesCall)
                     && UnwrapExpr(bytesCall.Callee).WrittenMemberAccess is (var bytesReceiver, var bytesMember)
                     && BytesMembers.Of(bytesMember) is { Parameter: { } slot } member
                     && member.Arity == bytesCall.Arguments.Length
                     && BytesMembers.NamesAByteString(TypeNameOf(bytesReceiver, ctx), ctx.Analysis):
            {
                CheckValue(bytesCall.Arguments[0], WrittenType.Simple(slot), ctx,
                    $"the argument of '{member.Name}' on a 'Bytes'");
                break;
            }

            case BoundCall application
                when UnwrapExpr(application.Callee) is BoundIt { Applied: BoundDeclarationSymbol subject }
                     && ctx.Analysis.FunctionsByName.TryGetValue(subject.Name, out var underTest):
            {
                foreach (var (value, type, source) in HirTyping.SubjectArguments(underTest, application))
                    CheckValue(value, type, ctx, source);
                break;
            }

            case BoundCall call when !ctx.NotCalls.Contains(call)
                                     && ctx.Analysis.CallParameterSlots(
                                         UnwrapExpr(call.Callee).Syntax, Scopes.At(call, ctx).Binders) is { } slots
                                     && slots.Count == call.Arguments.Length:
            {
                var callee = UnwrapExpr(call.Callee);
                var binders = Scopes.At(call, ctx).Binders;
                var declared = ctx.Analysis.DeclaredCallParameters(callee.Syntax);
                var slotTypes = ctx.Analysis.CallParameterTypes(callee.Syntax, binders);
                for (var i = 0; i < call.Arguments.Length; i++)
                {
                    if (slots[i] is { } slot && slotTypes?[i] is { } slotType)
                    {
                        CheckValue(call.Arguments[i], slotType, ctx,
                            $"parameter '{slot.Name}' of {DescribeCallee(callee)}");
                    }
                    else if (declared is { } parameters && parameters.Count == slots.Count
                             && parameters[i] is { Type: { } foreignType } foreign)
                    {
                        var source = $"parameter '{foreign.Name}' of {DescribeCallee(callee)}";
                        foreach (var leaf in BranchLeaves(call.Arguments[i]))
                            ReportIfConstantOutsideRange(leaf, ScopeType.Of(foreignType), ctx, source);
                    }
                }
                break;
            }

            case BoundCall ctorCall when !ctx.BuiltTargets.Contains(ctorCall) && VariantPayloadSlots(ctorCall, ctx) is { } payloads:
            {
                var callee = UnwrapExpr(ctorCall.Callee);
                var caseParams = CaseTypeParams(ctorCall, ctx);
                for (var i = 0; i < ctorCall.Arguments.Length && i < payloads.Count; i++)
                {
                    if (payloads[i] is not var (declared, meansTheSame))
                        continue;
                    ScopeType slot = declared;
                    if (NamesAny(declared, caseParams))
                    {
                        CheckPayloadLiterals(ctorCall.Arguments[i], ctx);
                        if (InstantiatedFieldSlot(ctorCall.Arguments[i], declared, caseParams, ctorCall.Type, ctx) is not { } instantiated)
                            continue;
                        slot = instantiated;
                    }
                    CheckDeclaredSlot(ctorCall.Arguments[i], slot, meansTheSame, ctx,
                        $"payload {i + 1} of {DescribeCallee(callee, "variant")}");
                }
                break;
            }
        }
    }

    private static void CheckStoredContainerAtBoundSlot(BoundExpr value, Context ctx)
    {
        var unwrapped = UnwrapExpr(value);
        if (ctx.Analysis.Facts.MisfitSlotAt(unwrapped.Syntax) is { } slot
            && ctx.Analysis.ResolveBaseType(slot)?.Base.Identity is
                BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" } container
            && unwrapped.Type is { } type
            && ctx.Analysis.ResolveBaseType(type)?.Base.Identity == container)
            CheckValue(unwrapped, slot, ctx);
    }

    internal static bool SeedTakesTheSlot(SyntaxView seed) =>
        BranchLeaves(seed).Any(BuildsList) || IntrinsicSeed(seed);

    private static SyntaxView? UnwrapSyntax(SyntaxView? view)
    {
        while (true)
        {
            if (view is ParenthesizedExpressionSyntax paren)
                view = paren.Expression;
            else if (view is ExpressionStatementSyntax stmt)
                view = stmt.Expression;
            else
                return view;
        }
    }

    private static IEnumerable<SyntaxView> BranchLeaves(SyntaxView? value)
    {
        var unwrapped = UnwrapSyntax(value);
        switch (unwrapped)
        {
            case null:
                yield break;
            case TernaryExpressionSyntax conditional:
                foreach (var leaf in BranchLeaves(conditional.ThenBranch)) yield return leaf;
                foreach (var leaf in BranchLeaves(conditional.ElseBranch)) yield return leaf;
                yield break;
            case MatchExpressionSyntax match:
                foreach (var arm in match.Arms)
                    foreach (var leaf in BranchLeaves(arm.Body))
                        yield return leaf;
                yield break;
            case TableExpressionSyntax table:
                foreach (var row in table.Rows)
                    foreach (var leaf in BranchLeaves(row.Result))
                        yield return leaf;
                yield break;
            case BlockSyntax:
                yield break;
            default:
                yield return unwrapped;
                yield break;
        }
    }

    private static bool IsListRepeat(SyntaxView view) =>
        view is CallExpressionSyntax { Arguments.Count: 2, Target: var target }
        && UnwrapSyntax(target) is QualifiedNameExpressionSyntax { Parts: ["List", "Repeat"] };

    private static bool AddedToList(SyntaxView view) =>
        view is CallExpressionSyntax { Arguments.Count: 1, Target: var target }
        && UnwrapSyntax(target) is MemberAccessExpressionSyntax { Object: { } receiver, MemberName: "add" }
        && BranchLeaves(receiver).Any(BuildsList);

    private static bool BuildsList(SyntaxView view) =>
        view is ListExpressionSyntax || IsListRepeat(view) || AddedToList(view);

    private static bool IntrinsicSeed(SyntaxView seed) =>
        BranchLeaves(seed).Any(leaf => leaf is CallExpressionSyntax call && IsIntrinsicSeedCall(call));

    private static bool IsIntrinsicSeedCall(CallExpressionSyntax call)
    {
        var member = UnwrapSyntax(call.Target) switch
        {
            MemberAccessExpressionSyntax { MemberName: { } m } => m,
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path => path.Parts[path.Parts.Count - 1],
            _ => null,
        };
        if (member is null || !IntrinsicMemberCalls.IsReserved(member))
            return false;
        return IntrinsicCallSignatures.CollectionOperation(member) switch
        {
            { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var i } =>
                i >= 0 && i < call.Arguments.Count && UnwrapSyntax(call.Arguments[i]) is LambdaExpressionSyntax { Body: not null },
            { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var i } =>
                i >= 0 && i < call.Arguments.Count,
            _ => false,
        };
    }

    private static bool SeedTakesTheSlot(BoundExpr seed) =>
        BranchLeaves(seed).Any(BuildsList) || IntrinsicSeed(seed);

    private static bool IntrinsicSeed(BoundExpr seed) =>
        BranchLeaves(seed).Any(leaf =>
            UnwrapExpr(leaf) is BoundCall call && (ElementCallbackBodyOf(call) is not null || FoldSeedOf(call) is not null));

    private static BoundExpr? FoldSeedOf(BoundCall call)
    {
        var callee = UnwrapExpr(call.Callee);
        var member = callee.WrittenMemberAccess is (_, var m) ? m
            : callee.WrittenPath is { Count: >= 2 } path ? path[path.Count - 1]
            : null;
        return member is not null
            && IntrinsicMemberCalls.IsReserved(member)
            && IntrinsicCallSignatures.CollectionOperation(member) is
                { ResultKind: CollectionResultKind.FoldSeed, ResultArgumentIndex: var index }
            && index >= 0 && index < call.Arguments.Length
                ? call.Arguments[index]
                : null;
    }

    private static BoundExpr? ConstantCallbackOf(BoundCall call) =>
        ElementCallbackBodyOf(call) is { } body && IsConstantBody(body) ? body : null;

    private static bool IsConstantBody(BoundExpr body)
    {
        var leaves = BranchLeaves(body).ToList();
        return leaves.Count > 0 && leaves.All(IsConstant);
    }

    private static bool IsTargetTypedBody(BoundExpr body)
    {
        var unwrapped = UnwrapExpr(body);
        if (IsBranching(unwrapped))
            return true;
        var leaves = BranchLeaves(unwrapped).ToList();
        return leaves.Count > 0 && leaves.All(leaf =>
            IsConstant(leaf) || UnwrapExpr(leaf) is BoundSome || IsNone(leaf) || BuildsList(UnwrapExpr(leaf)));
    }

    private static bool IsNone(BoundExpr node) => UnwrapExpr(node) switch
    {
        BoundNone => true,
        BoundLiteral { Kind: LiteralKind.None } => true,
        BoundReference { SelfObject: null, Name: "None" } and not BoundFieldReference { WrittenWithSelf: true } => true,
        _ => false,
    };

    private static bool IsOptionSlot(ScopeType slot, Context ctx) =>
        ListSlotOf(slot, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 };

    private static BoundExpr? ElementCallbackBodyOf(BoundExpr expr)
    {
        if (expr is not BoundCall call)
            return null;
        var callee = UnwrapExpr(call.Callee);
        var member = callee.WrittenMemberAccess is (_, var m) ? m
            : callee.WrittenPath is { Count: >= 2 } path ? path[path.Count - 1]
            : null;
        if (member is null
            || !IntrinsicMemberCalls.IsReserved(member)
            || IntrinsicCallSignatures.CollectionOperation(member) is not
                { ResultKind: CollectionResultKind.LambdaList, ResultArgumentIndex: var index }
            || index < 0 || index >= call.Arguments.Length
            || UnwrapExpr(call.Arguments[index]) is not BoundLambda { Body: var body })
        {
            return null;
        }
        return body;
    }

    private static IEnumerable<BoundList> ListLeavesOf(BoundExpr seed) =>
        BranchLeaves(seed).OfType<BoundList>();

    private static void ReportUntypedEmptyList(BoundList list, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || TypedByAUse(list, ctx))
            return;
        if (ctx.InferredLetLeaves.TryGetValue(list, out var initializer)
            && !SameSyntax.Instance.Equals(initializer, list)
            && ASiblingTypesAsAList(initializer, ctx))
        {
            return;
        }
        var position = ctx.InferredLetValues.Contains(list) || ctx.InferredLetLeaves.ContainsKey(list)
            ? "the value of a `let` that states no type"
            : ctx.FoldSeeds.Contains(list) && !ctx.TargetedFoldSeeds.Contains(list)
                ? "the seed of a `fold` whose result no declared list type targets"
                : null;
        if (position is null)
            return;
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"An empty list literal here is {position}, so it has no element type. "
            + "Write the typed empty list `List<T> { }`, or declare the type the value fills.",
            DiagnosticSeverity.Error,
            list.Location)
        {
            Length = list.End is { } end && end.Line == list.Location.Line
                ? Math.Max(1, end.Column - list.Location.Column)
                : 1,
        });
    }

    private static bool TypedByAUse(BoundExpr value, Context ctx) =>
        ctx.Analysis.Facts.UsedAtTwoTypes(value.Syntax)
        || ctx.Analysis.Facts.IsPinnedValue(value.Syntax)
        || ctx.InferredLetLeaves.TryGetValue(value, out var initializer)
           && ctx.Analysis.Facts.IsPinnedValue(initializer.Syntax);

    private static void RecordIfUntypedNone(BoundExpr value, bool seed, Context ctx)
    {
        var leaves = BranchLeaves(value).ToList();
        if (leaves.All(IsNone))
        {
            foreach (var leaf in leaves)
                ctx.UntypedNones[UnwrapExpr(leaf)] = seed;
        }
    }

    private static void ReportUntypedNone(BoundExpr none, bool seed, Context ctx)
    {
        if (ctx.Surface != Surface.Executable || TypedByAUse(none, ctx))
            return;
        var position = seed
            ? "the seed of a `fold` whose result no declared `Option` type targets"
            : "the value of a `let` that states no type";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.NoneNeedsOptionType,
            $"`None` here is {position}, so it has no payload type. Declare the `Option<T>` type the value fills.",
            DiagnosticSeverity.Error,
            none.Location));
    }

    private static void ReportIfUntargetedBranchesDisagree(BoundNode node, Context ctx)
    {
        if (ctx.Surface != Surface.Executable)
            return;
        var analysis = ctx.Analysis;
        IEnumerable<BoundExpr> roots = node switch
        {
            BoundLet { Annotation: null, Value: var value } let when analysis.Facts.PinOf(let.Syntax) is null => [value],
            BoundConditional conditional => [conditional.Condition],
            BoundIf conditional => [conditional.Condition],
            BoundBinary { Operator: "==" or "!=" } equality
                when TypesAsNothing(equality.Left, ctx) && TypesAsNothing(equality.Right, ctx) =>
                [equality.Left, equality.Right],
            BoundExpr member when member.WrittenMemberAccess is (var receiver, var memberName)
                && IntrinsicMemberCalls.IsReserved(memberName) && !ctx.SlottedValues.Contains(UnwrapExpr(receiver)) => [receiver],
            _ => [],
        };
        foreach (var root in roots)
        {
            foreach (var disagreement in analysis.Facts.DisagreementsBelow(UnwrapExpr(root).Syntax))
            {
                if (analysis.Facts.JoinAt(disagreement.Branch)?.RefusedSiblings == true) continue;
                if (ctx.DisagreeingBranches.Add(disagreement.Branch.Node))
                    ctx.Diagnostics.Add(Diagnose(disagreement, node is BoundConditional or BoundIf));
            }
        }
    }

    private static Diagnostic Diagnose(BranchDisagreement disagreement, bool booleanCondition)
    {
        var (earlier, other) = (disagreement.Earlier.Name.Format(), disagreement.Other.Name.Format());
        var reason = disagreement.Mismatch switch
        {
            null => disagreement.BuiltInReason ?? "neither converts to the other",
            { Kind: ConversionLattice.Misfit.TypeArguments } =>
                "their type arguments differ, and branches join no two instances of one declaration",
            _ when disagreement.Unions.Count > 0 =>
                "they fit "
                + string.Join(" and ", disagreement.Traits.Select(trait => $"the trait `{trait.Name.Format()}`")
                    .Concat(disagreement.Unions.Select(union => $"the union `{union.Name.Format()}`")))
                + ", and nothing here picks one",
            _ when disagreement.Traits.Count > 1 =>
                $"they share the traits {string.Join(" and ", disagreement.Traits.Select(trait => $"`{trait.Name.Format()}`"))}, "
                + "and nothing here picks one",
            var mismatch => TypeProse.Reason(mismatch, "their"),
        };
        var kind = disagreement.Branch switch
        {
            TernaryExpressionSyntax => "`? :`",
            MatchExpressionSyntax => "`match`",
            TableExpressionSyntax => "`match`",
            _ => "block",
        };
        var message = $"The branches of this {kind} give `{earlier}` and `{other}`, which have no common type: "
            + reason + (booleanCondition
                ? ". Every result of an `if` condition must convert to `Boolean`."
                : ". Nothing here states the type the value fills. "
                    + "Make every branch give one type, or state the type, as `let v: T = …` does.");
        return disagreement.Mismatch switch
        {
            null => new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            { Kind: ConversionLattice.Misfit.TypeArguments } => new Diagnostic(
                DiagnosticCodes.GenericTypeArgumentMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
            _ => new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch, message, DiagnosticSeverity.Error, disagreement.Result.Location),
        };
    }

    private static bool TypesAsNothing(BoundExpr operand, Context ctx) =>
        ReadType(operand, ctx) is null;

    private static bool ASiblingTypesAsAList(BoundExpr initializer, Context ctx)
    {
        var analysis = ctx.Analysis;
        var leaves = BranchLeaves(initializer).ToList();
        var joined = HirTyping.JoinTypes(
            leaves.Select(l => l.View).OfType<SyntaxView>(), analysis.Facts.TypeOf, analysis.Facts, analysis);
        return joined is null || analysis.Facts.IsReadMerge(initializer.Syntax)
            ? Lists(null) || joined is not null && Lists(joined)
            : Lists(joined);

        bool Lists(Dictionary<SyntaxView, BoundType?>? view)
        {
            var typed = new List<BoundType>();
            foreach (var leaf in leaves)
            {
                if (leaf is BoundList { Elements.Length: 0 })
                    continue;
                if ((view is not null && leaf.View is { } leafView && view.TryGetValue(leafView, out var join)
                        ? join
                        : ReadType(leaf, ctx)) is not { } type)
                {
                    return false;
                }
                typed.Add(type);
            }
            return ConversionLattice.CommonType(typed, analysis) is { } common
                && analysis.ResolveBaseType(common)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" } };
        }
    }

    private static void ReportUntargetedListConflict(BoundList list, Context ctx)
    {
        var analysis = ctx.Analysis;
        if (analysis.Facts.JoinAt(list.Syntax)?.RefusedSiblings == true) return;
        if (list.View is not ListExpressionSyntax listSyntax) return;
        var scopes = Scopes.At(list, ctx);
        var composition = HirReader.After.ComposeList(
            listSyntax,
            scopes.Scope,
            scopes.Types,
            scopes.BoundTypes,
            analysis,
            scopes.Binders,
            analysis.Facts.HasNoSlot(listSyntax)
                ? HirTyping.JoinTypes(listSyntax.Elements, analysis.Facts.TypeOf, analysis.Facts, analysis)
                : null);
        if (composition.Kind != HirReader.ListCompositionKind.Conflict)
            return;

        var names = composition.ElementTypes
            .Select(type => type.Name.Format())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (names.Count < 2) return;
        var choices = composition.ElementTypes
            .GroupBy(type => type.Name.Format(), StringComparer.Ordinal)
            .Select(group => group.First())
            .Where(target => composition.ElementTypes.All(
                source => analysis.ValueFitsSlot(source, target)))
            .Select(target => $"`List<{target.Name.Format()}>`")
            .ToList();
        var remedy = choices.Count > 0
            ? $"Add a direct {string.Join(" or ", choices)} type annotation."
            : "Make the elements compatible or add a compatible direct `List<T>` type annotation.";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ListLiteralNeedsElementType,
            $"List literal mixes {string.Join(" and ", names.Select(name => $"`{name}`"))}. "
            + remedy,
            DiagnosticSeverity.Error,
            list.Location)
        {
            Length = list.End is { } end && end.Line == list.Location.Line
                ? Math.Max(1, end.Column - list.Location.Column)
                : 1,
        });
    }

    private static IEnumerable<BoundNode> EvaluatedNodes(BoundNode root)
    {
        var pending = new Stack<BoundNode>();
        var scratch = new List<BoundNode>(8);
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            switch (current)
            {
                case BoundConversion conversion:
                    pending.Push(conversion.Operand);
                    continue;
                case BoundLanding landing:
                    pending.Push(landing.Operand);
                    continue;
                case BoundPresentRead read:
                    pending.Push(read.Operand);
                    continue;
            }
            yield return current;
            if (current is BoundMemberAccess && current.WrittenPath is not null)
                continue;
            scratch.Clear();
            HirWalk.AppendEvaluatedChildren(current, scratch);
            for (var i = scratch.Count - 1; i >= 0; i--)
                pending.Push(scratch[i]);
        }
    }

    private static void WalkPatternSites(BoundNode root, Context ctx)
    {
        foreach (var node in EvaluatedNodes(root))
        {
            switch (node)
            {
                case BoundMatch match:
                    var handling = match.Handled;
                    foreach (var arm in match.Arms)
                    {
                        if (handling is not null
                            && !arm.Pattern.IsWildcard
                            && !RejectionSites.IsValueArm(handling, arm.Pattern.Syntax, ctx.Analysis))
                        {
                            if (RejectionSites.ErrorDomainOf(handling, ctx.ModuleLookup) is { } errors)
                                CheckPatternSlots(arm.Pattern, ctx, ContextOfDeclaringModule(errors, ctx));
                            continue;
                        }
                        CheckPatternSlots(arm.Pattern, ctx, ctx);
                    }
                    break;

                case BoundTable table:
                    foreach (var row in table.Rows)
                        for (var i = 0; i < row.Patterns.Length && i < table.Inputs.Length; i++)
                            CheckPatternSlots(row.Patterns[i], ctx, ctx);
                    break;
            }
        }
    }

    private static Context ContextOfDeclaringModule(VariantDomain union, Context ctx)
    {
        if (union.DeclaringModule is not { } owner
            || string.Equals(owner, ctx.ConsumingModule, StringComparison.Ordinal)
            || !ctx.ModuleLookup.TryGetValue(owner, out var declaring))
            return ctx;
        var symbols = new SymbolTable(declaring.Name);
        symbols.Register(declaring);
        var declaringHir = ctx.Hir.Declaring(declaring);
        return new Context(
            declaringHir,
            symbols,
            declaringHir.Analysis,
            ctx.ModuleLookup,
            declaring.Name,
            ctx.NotCalls,
            ctx.Diagnostics)
        {
            Surface = ctx.Surface,
            IsForeignContext = true,
        };
    }

    private static void CheckPatternSlots(BoundPattern pattern, Context typing, Context ctx)
    {
        if (pattern.View is not { } patternView)
            return;
        var analysis = typing.Analysis;
        var positions = new List<PatternPosition>();
        PatternPositions.Collect(
            patternView,
            analysis.Facts.PatternSlotOf(patternView),
            describes: null,
            analysis,
            node =>
            {
                var expr = typing.Hir.Expression(node) ?? typing.Hir.Bind(node);
                return ClassifyExpr(expr, ctx) is "Integer" or "Decimal" or "Rational"
                       || ContainsPlainDivision(expr);
            },
            positions);

        var injectionScope = analysis.VariantInjectionScope();
        foreach (var position in positions)
        {
            if (position.Slot is not { } held || position.Describes is null
                || DeclaredTypeSubjects.ResolveBound(held, analysis, injectionScope)?.Identity.TerminalTypeName
                    is not { } declared)
                continue;
            var posExpr = typing.Hir.Expression(position.Node) ?? typing.Hir.Bind(position.Node);
            ReportIfNarrowing(
                posExpr, WrittenType.Simple(declared), ctx,
                $"the pattern position '{position.Describes}'");
        }
    }

    private static List<(WrittenType Declared, bool MeansTheSame)?>? VariantPayloadSlots(BoundCall call, Context ctx)
    {
        var analysis = ctx.Analysis;
        var callee = UnwrapExpr(call.Callee);
        if (callee.WrittenName is not null)
            return (BoundModule.SymbolOf(callee) ?? call.Target) is BoundVariantSymbol named
                && analysis.VariantDomainOf(named.Owner, analysis.VariantInjectionScope())?.PayloadOf(named.Name) is { } payload
                && payload.Count == call.Arguments.Length
                    ? [.. payload.Select(field => ((WrittenType, bool)?)(field.Type,
                        ctx.TypeScope.MemberTypeMeansTheSame(named.Owner.Name.Head, field.Type.Head)))]
                    : null;
        if (callee.WrittenPath is not { Count: >= 2 } parts)
            return null;
        if (OwnerSpellingOf(parts, analysis) is not { } owner)
            return null;

        var scope = ctx.TypeScope;

        var variant = parts[parts.Count - 1];
        if ((BoundModule.SymbolOf(callee) ?? call.Target) is BoundVariantSymbol { Owner: var union, Name: var caseName }
            && analysis.VariantDomainOf(union, analysis.VariantInjectionScope())?.TypeCaseOf(caseName) is { } caseType)
            return call.Arguments.Length == 1 ? [(caseType, scope.MemberTypeMeansTheSame(owner, caseType.Head))] : null;
        var payloads = new List<(WrittenType, bool)?>(call.Arguments.Length);
        var any = false;
        for (var i = 0; i < call.Arguments.Length; i++)
        {
            var declared = analysis.VariantPayloadTypeRef(owner, variant, i);
            any |= declared is not null;
            payloads.Add(declared is null ? null : (declared, scope.MemberTypeMeansTheSame(owner, declared.Head)));
        }
        return any ? payloads : null;
    }

    private static string? OwnerSpellingOf(IReadOnlyList<string> parts, ModuleAnalysis? analysis)
    {
        if (parts.Count < 2)
            return null;
        var index = parts[parts.Count - 2] == "Variants" && analysis?.ReadsTheHolder(parts) != false
            ? parts.Count >= 3 ? parts.Count - 3 : -1
            : parts.Count - 2;
        return index < 0 ? null : string.Join(".", parts.Take(index + 1));
    }

    private static void CheckDeclaredSlot(BoundExpr value, ScopeType declared, bool meansTheSame, Context ctx, string source)
    {
        if (meansTheSame)
        {
            CheckValue(value, declared, ctx, source);
            return;
        }
        foreach (var leaf in BranchLeaves(value))
            ReportIfConstantOutsideRange(leaf, declared, ctx, source);
    }

    private static ScopeType? InstantiatedFieldSlot(
        BoundExpr value, ScopeType fieldType, IReadOnlyList<string> typeParams, BoundType? instance, Context ctx)
    {
        var analysis = ctx.Analysis;
        if (!NamesAny(fieldType, typeParams))
            return null;
        var unwrapped = UnwrapExpr(value);
        if ((analysis.Facts.MisfitSlotAt(unwrapped.Syntax) ?? analysis.Facts.SlotAt(unwrapped.Syntax)) is { } slot
            && !NamesAny(slot, typeParams))
            return slot;
        if (instance is null || instance.TypeArguments.Count != typeParams.Count)
            return null;
        var arguments = new Dictionary<string, BoundType>(StringComparer.Ordinal);
        for (var i = 0; i < typeParams.Count; i++)
            arguments[typeParams[i]] = instance.TypeArguments[i];
        if (fieldType.Bind(analysis) is { } declared)
            return Substituted(declared, arguments);
        // Temporary (#1651): a written field type that does not bind is read by its spelling.
        return fieldType is ScopeType.Written { Type: var written } ? ScopeType.Of(SpelledSubstituted(written, arguments)) : null;

        // The written field type with each type parameter it names by itself read as the instance's argument.
        static BoundType Substituted(BoundType type, Dictionary<string, BoundType> arguments) =>
            type.Name.Arguments.Count == 0 && arguments.TryGetValue(type.Name.Head, out var argument)
                ? argument
                : type.TypeArguments.Count == 0
                    ? type
                    : BoundType.Made(type.Name.Head, type.Identity,
                        [.. type.TypeArguments.Select(arg => Substituted(arg, arguments))], type.Location);

        static WrittenType SpelledSubstituted(WrittenType type, Dictionary<string, BoundType> arguments) =>
            type.Arguments.Count == 0 && arguments.TryGetValue(type.Head, out var argument)
                ? WrittenType.Of(argument.Name, argument.Location)
                : WrittenType.Of(
                    new TypeName(type.Head, [.. type.Arguments.Select(arg => SpelledSubstituted(arg, arguments).Name)]),
                    type.Location);
    }

    private static void CheckPayloadLiterals(BoundExpr value, Context ctx)
    {
        var unwrapped = UnwrapExpr(value);
        if (ctx.Surface == Surface.Executable && ctx.Lowered
            && ctx.Analysis.Facts.SlotAt(unwrapped.Syntax) is { } slot)
            IntegerRangeAnalyzer.CheckSlotLiterals(unwrapped, slot, ctx.Analysis, ctx.AfterTyping);
    }

    private static IReadOnlyList<string> CaseTypeParams(BoundCall construction, Context ctx) =>
        (BoundModule.SymbolOf(UnwrapExpr(construction.Callee)) ?? construction.Target) is BoundVariantSymbol { Owner: var union }
            ? CaseTypeParams(union, ctx.Analysis)
            : [];

    private static IReadOnlyList<string> CaseTypeParams(BoundType union, ModuleAnalysis analysis) =>
        analysis.DeclarationOf(union)?.Declaration is UnionDeclarationSyntax declaration ? declaration.TypeParams : [];

    private static bool NamesAny(ScopeType type, IReadOnlyList<string> names) =>
        type.Arguments.Count == 0 && names.Contains(type.Head) || type.Arguments.Any(arg => NamesAny(arg, names));

    private static IReadOnlyList<string> TypeParamsOf(DeclarationSyntax? declaration) => declaration switch
    {
        RecordDeclarationSyntax record => record.TypeParams,
        _ => [],
    };

    private static string DescribeCallee(BoundExpr callee, string noun = "function") =>
        callee.WrittenName is { } name ? $"{noun} '{name}'"
        : callee.WrittenPath is { } parts ? $"{noun} '{string.Join(".", parts)}'"
        : "the callee";

    private static IReadOnlyList<FieldDeclarationSyntax>? FieldsOf(string typeName, Context ctx) =>
        ctx.Symbols.ResolveType(typeName)?.Syntax is RecordDeclarationSyntax record ? record.Fields : null;

    private static bool IsTheBuiltInItself(string typeName, Context ctx) =>
        IsTheBuiltInItself(typeName, ctx.VisibleAliases);

    public static bool IsTheBuiltInItself(string typeName, VisibleAliases aliases) =>
        ConversionLattice.Governs(typeName, typeName) && !aliases.Shadows(typeName);

    public readonly struct VisibleAliases
    {
        private readonly HashSet<string>? _names;

        private VisibleAliases(HashSet<string> names) => _names = names;

        public static VisibleAliases For(
            ParsedModule module, IReadOnlyList<ParsedModule>? scope)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var moduleSyntax = VariantDomains.TryModuleSyntax(module);
            if (moduleSyntax is not null)
                foreach (var alias in moduleSyntax.Declarations.OfType<TypeAliasDeclarationSyntax>())
                    if (alias.Name is { } aliasName)
                        names.Add(aliasName);

            if (scope is null || moduleSyntax is null)
                return new VisibleAliases(names);

            var byPath = new Dictionary<string, ParsedModule>(StringComparer.Ordinal);
            foreach (var other in scope)
                if (!ReferenceEquals(other, module) && !byPath.ContainsKey(other.Name))
                    byPath[other.Name] = other;

            foreach (var import in moduleSyntax.Imports)
            {
                if (import.ModulePath is not { } path
                    || !byPath.TryGetValue(path, out var imported)
                    || VariantDomains.TryModuleSyntax(imported) is not { } importedSyntax)
                    continue;
                var selective = import.TypeList.Count > 0
                    ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                    : null;
                foreach (var alias in importedSyntax.Declarations.OfType<TypeAliasDeclarationSyntax>())
                    if (alias.Name is { } importedAliasName && (selective is null || selective.Contains(importedAliasName)))
                        names.Add(importedAliasName);
            }

            return new VisibleAliases(names);
        }

        public bool Shadows(string typeName) => _names?.Contains(typeName) == true;
    }

    public static bool ConstantSpellsSlot(SyntaxView value, string slotBase) =>
        TargetTypesToItsSlot(value, slotBase);

    public static bool ConstantSpellsSlot(SyntaxNode value, string slotBase) =>
        SyntaxView.Of(value) is { } view && TargetTypesToItsSlot(view, slotBase);

    internal static bool ConstantSpellsSlot(BoundExpr value, string slotBase) =>
        TargetTypesToItsSlot(value, slotBase);

    public static bool IsConstant(SyntaxView value) =>
        UnwrapSyntax(value) switch
        {
            LiteralExpressionSyntax => true,
            UnaryExpressionSyntax { Operator: "-", Operand: { } operand } => IsConstant(operand),
            BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } =>
                IsConstant(left) && IsConstant(right),
            _ => false,
        };

    public static bool IsConstant(SyntaxNode value) =>
        SyntaxView.Of(value) is { } view && IsConstant(view);

    internal static bool IsConstant(BoundExpr value) =>
        UnwrapExpr(value) switch
        {
            BoundLiteral => true,
            BoundUnary { Operator: "-" } neg => IsConstant(neg.Operand),
            BoundBinary { Operator: "+" or "-" or "*" } b => IsConstant(b.Left) && IsConstant(b.Right),
            _ => false,
        };

    private static bool TargetTypesToItsSlot(SyntaxView value, string slotBase, bool bare = true) =>
        UnwrapSyntax(value) switch
        {
            LiteralExpressionSyntax { LiteralKind: LiteralKind.String } =>
                string.Equals(slotBase, "String", StringComparison.Ordinal)
                || (bare && StringLiteralScalars.Contains(slotBase)),
            LiteralExpressionSyntax { LiteralKind: LiteralKind.Integer } => ConversionLattice.IsNumeric(slotBase),
            LiteralExpressionSyntax { LiteralKind: LiteralKind.Decimal } =>
                slotBase is "Decimal" or "Rational",
            LiteralExpressionSyntax { LiteralKind: LiteralKind.Boolean } =>
                string.Equals(slotBase, "Boolean", StringComparison.Ordinal),
            UnaryExpressionSyntax { Operator: "-", Operand: { } operand } =>
                TargetTypesToItsSlot(operand, slotBase, bare: false),
            BinaryExpressionSyntax { Operator: "+" or "-" or "*", Left: { } left, Right: { } right } =>
                TargetTypesToItsSlot(left, slotBase, bare: false)
                && TargetTypesToItsSlot(right, slotBase, bare: false),
            _ => false,
        };

    private static bool TargetTypesToItsSlot(BoundExpr value, string slotBase, bool bare = true) =>
        UnwrapExpr(value) switch
        {
            BoundLiteral { Kind: LiteralKind.String } =>
                string.Equals(slotBase, "String", StringComparison.Ordinal)
                || (bare && StringLiteralScalars.Contains(slotBase)),
            BoundLiteral { Kind: LiteralKind.Integer } => ConversionLattice.IsNumeric(slotBase),
            BoundLiteral { Kind: LiteralKind.Decimal } =>
                slotBase is "Decimal" or "Rational",
            BoundLiteral { Kind: LiteralKind.Boolean } =>
                string.Equals(slotBase, "Boolean", StringComparison.Ordinal),
            BoundUnary { Operator: "-" } neg => TargetTypesToItsSlot(neg.Operand, slotBase, bare: false),
            BoundBinary { Operator: "+" or "-" or "*" } b =>
                TargetTypesToItsSlot(b.Left, slotBase, bare: false)
                && TargetTypesToItsSlot(b.Right, slotBase, bare: false),
            _ => false,
        };

    private static readonly HashSet<string> StringLiteralScalars =
        new(HostTypeMapping.StringLiteralScalarNames, StringComparer.Ordinal);

    private static void ReportIfSlotMismatch(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        if (AggregateValue(value, requiredType, ctx) is { } aggregate)
        {
            ReportSlotMismatch(value, aggregate, requiredType.Head, source, ctx);
            return;
        }
        if (ReportIfTraitNotDeclared(value, requiredType, ctx, source))
            return;
        // A value of another declaration is the typing pass's refusal.
        if (ReportIfKindsDiffer(value, requiredType, ctx, source))
            return;

        var slotName = requiredType.Head;
        if (ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 })
        {
            ReportIfOptionPayloadMismatch(value, requiredType, ctx, source);
            return;
        }
        if (ListElementTarget(requiredType, ctx) is not null
            || ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 })
        {
            ReportIfStoredElementMismatch(value, requiredType, ctx, source);
            return;
        }
        // A result converts each arm, but never across kinds.
        if (ListSlotOf(requiredType, ctx) is { Identity: BoundTypeIdentity.BuiltIn { Name: "Result" }, TypeArguments.Count: 2 }
            && ReportIfStoredElementMismatch(value, requiredType, ctx, source))
        {
            return;
        }
        if (Capabilities.IsCapabilityOnlyType(slotName) && !ctx.VisibleAliases.Shadows(slotName))
        {
            ReportIfNotALiteralText(value, slotName, ctx, source);
            return;
        }
        if (!IsTheBuiltInItself(slotName, ctx))
            return;
        if (TargetTypesToItsSlot(value, slotName))
            return;
        var unwrapped = UnwrapExpr(value);
        if (!ConversionLattice.IsNumeric(slotName)
            && !IsBranching(unwrapped)
            && HoldsDivisionOrRounding(unwrapped))
        {
            if (TableBase(unwrapped, ctx) is { } given
                && ConversionLattice.Governs(given, slotName) && !ConversionLattice.Accepts(given, slotName))
            {
                ReportSlotMismatch(unwrapped, given, slotName, source, ctx);
            }
            return;
        }
        if (unwrapped is BoundRounded rounded)
        {
            if (TableBase(rounded, ctx) is { } roundedType
                && ConversionLattice.Governs(roundedType, slotName)
                && !ConversionLattice.Accepts(roundedType, slotName))
                ReportSlotMismatch(unwrapped, roundedType, slotName, source, ctx,
                    "Use an explicit exact representation conversion after rounding");
            return;
        }
        var declared = ValueType(unwrapped, ctx);
        declared ??= HostJoinedLetType(unwrapped, ctx);
        if (declared is null || !IsTheBuiltInItself(declared, ctx))
            return;

        if (!ConversionLattice.Governs(declared, slotName))
            return;
        if (ConversionLattice.Accepts(declared, slotName))
            return;

        ReportSlotMismatch(unwrapped, declared, slotName, source, ctx);
    }

    private static bool ReportIfTraitNotDeclared(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        var analysis = ctx.Analysis;
        if (UnwrapExpr(value) is BoundSome some && OptionPayloadOf(requiredType, ctx) is { } payload)
        {
            var refused = false;
            foreach (var leaf in BranchLeaves(some.Value))
                refused |= ReportIfTraitNotDeclared(leaf, payload, ctx, source);
            return refused;
        }
        if (requiredType.Bind(analysis) is not { } slotType
            || TraitConformance.TraitOf(slotType, analysis) is not { } trait
            || ReadType(value, ctx) is not { } valueType
            || TraitConformance.UndeclaredBy(valueType, trait, analysis) is not { } declaration)
        {
            return false;
        }
        var where = source is null ? "here" : $"here by {source}";
        var remedy = declaration.KindWithoutTraits is { } kind
            ? $"{(kind == "trait" ? "A" : "An")} {kind} declares no traits, so pass a value of a type that declares `{trait.Name}`."
            : $"Add `: {trait.Name}` to the declaration of `{declaration.Name}`, or pass a value of a type that declares it.";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.TraitConformanceNotDeclared,
            $"A value of type `{valueType.Name.Format()}` cannot fill the `{requiredType.Format()}` slot required {where}: "
            + $"`{declaration.Name}` does not declare `{trait.Name}`, and matching members do not make it conform. "
            + remedy,
            DiagnosticSeverity.Error,
            UnwrapExpr(value).Location));
        return true;
    }

    private static bool ReportIfKindsDiffer(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        var analysis = ctx.Analysis;
        if (requiredType.Bind(analysis) is not { } slotType)
            return false;
        if (ReadType(value, ctx) is { } valueType)
            return ReportIfKindsClash(value, valueType, slotType, requiredType.Format(), source, ctx);
        var refused = false;
        var unwrapped = UnwrapExpr(value);
        foreach (var result in analysis.Facts.ResultsAt(unwrapped.Syntax, slotType, analysis))
        {
            if (!ReferenceEquals(result.Node.Node, unwrapped.Syntax)
                && result.Type is { } resultType)
                refused |= ReportIfKindsClash(
                    ctx.Hir.Expression(result.Node) ?? ctx.Hir.Bind(result.Node),
                    resultType, result.Slot, result.Slot.Name.Format(), source, ctx);
        }
        return refused;
    }

    private static bool ReportIfKindsClash(
        BoundExpr value, BoundType valueType, BoundType slotType, string slotName, string? source, Context ctx)
    {
        var analysis = ctx.Analysis;
        valueType = analysis.AtItsUnion(valueType);
        if (ConversionLattice.KindClash(valueType, slotType, analysis) is { } clash)
        {
            if (MapEntry.Is(valueType))
                ReportEntryClash(value, valueType, slotType, slotName, source, ctx);
            else
                ReportKindClash(value, valueType, slotName, clash, source, ctx);
            return true;
        }
        if (ConversionLattice.StoredLands(valueType, slotType, analysis)
            || ConversionLattice.ElementClash(valueType, slotType, analysis) is not { } element)
            return false;
        if (MapEntry.Is(element.Value))
        {
            ReportEntryClash(value, valueType, element.Slot, slotName, source, ctx);
            return true;
        }
        var where = source is null ? "here" : $"here by {source}";
        var valueName = valueType.Name.Format();
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DeclaredTypeMismatch,
            $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: it holds "
            + $"`{element.Value.Name.Format()}` where `{element.Slot.Name.Format()}` is required: "
            + $"{TypeProse.ElementReason(element, analysis)}. Pass a value of type `{slotName}`, or declare the slot as `{valueName}`.",
            DiagnosticSeverity.Error,
            UnwrapExpr(value).Location));
        return true;
    }

    private static void ReportEntryClash(
        BoundExpr value, BoundType valueType, BoundType wanted, string slotName, string? source, Context ctx) =>
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Capitalised(MapEntry.Spell(valueType))} cannot fill the `{slotName}` slot required "
            + (source is null ? "here" : $"here by {source}")
            + $": an entry is not {TypeProse.Describe(wanted.Name.Format())}. Read its `Key` or its `Value`, as in `kv.Value`.",
            DiagnosticSeverity.Error,
            UnwrapExpr(value).Location));

    private static void ReportKindClash(
        BoundExpr value, BoundType valueType, string slotName, ConversionLattice.Clash clash, string? source, Context ctx)
    {
        var where = source is null ? "here" : $"here by {source}";
        var valueName = valueType.Name.Format();
        var declared = ctx.Analysis.ResolveBaseType(valueType)?.Base is { } valueBase
            && ConversionLattice.IsDeclaredKind(valueBase, ctx.Analysis);
        var lead = $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: ";
        // Each code is raised by name, so the prose gate reads its severity.
        ctx.Diagnostics.Add(clash == ConversionLattice.Clash.NotAnOption
            ? new Diagnostic(
                declared ? DiagnosticCodes.DeclaredTypeMismatch : DiagnosticCodes.ScalarSlotTypeMismatch,
                lead + $"`{valueName}` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it.",
                DiagnosticSeverity.Error,
                UnwrapExpr(value).Location)
            : new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                lead + TypeProse.KindClash(clash)
                + (clash == ConversionLattice.Clash.BuiltInError
                    ? $"Pass a value of type `{slotName}`."
                    : $"Pass a value of type `{slotName}`, or declare the slot as `{valueName}`."),
                DiagnosticSeverity.Error,
                UnwrapExpr(value).Location));
    }

    private static BoundType? EffectiveAccumulator(BoundCall fold, Context ctx) =>
        ctx.ListSlotOfFold.TryGetValue(fold, out var slot) ? Bind(slot, ctx) : null;

    private static BoundExpr? RetypeFoldCallback(BoundCall fold, Context ctx)
    {
        var scopes = Scopes.At(fold, ctx);
        if (EffectiveAccumulator(fold, ctx) is not { } accumulator
            || fold.View is not CallExpressionSyntax foldSyntax
            || HirReader.After.FoldStep(
                foldSyntax, accumulator, scopes.Scope, scopes.Types, scopes.BoundTypes,
                ctx.Analysis, scopes.Binders)
                is not var (_, step))
        {
            return null;
        }
        foreach (var site in HirReader.After.CollectUnder(
                     step.Body, step.Scope, step.Types, step.BoundTypes, ctx.Analysis, static _ => true))
        {
            ctx.RetypedScopes[site.Node.Node] = new Scopes(site.Scope, site.Types, site.BoundTypes, site.Binders);
        }
        return ctx.Hir.Expression(step.Body) ?? ctx.Hir.Bind(step.Body);
    }

    private static void ReportIfNotALiteralText(BoundExpr value, string slotName, Context ctx, string? source)
    {
        var unwrapped = UnwrapExpr(value);
        if (unwrapped is BoundLiteral { Kind: LiteralKind.String } or BoundNone)
            return;
        var where = source is null ? "here" : $"here by {source}";
        var what = ValueType(unwrapped, ctx) is { } declared
            ? TypeProse.Describe(declared)
            : $"`{unwrapped.Spelling}`";
        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Capitalised(what)} cannot fill the `{slotName}` slot required {where}: "
            + $"only a literal locale text spells a `{slotName}`. Write the text in the row, as in \"sv-SE\".",
            DiagnosticSeverity.Error,
            unwrapped.Location));
    }

    private static void ReportSlotMismatch(
        BoundExpr value, string declared, string slotName, string? source, Context ctx,
        string? remedy = null)
    {
        var where = source is null ? "here" : $"here by {source}";

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.Describe(declared)} cannot fill the `{slotName}` "
            + $"slot required {where}: "
            + (remedy ?? TypeProse.Remedy(declared, slotName)) + ".",
            DiagnosticSeverity.Error,
            UnwrapExpr(value).Location));
    }

    private static string? AggregateValue(BoundExpr value, ScopeType slot, Context ctx) =>
        slot.Bind(ctx.Analysis) is { } slotType
        && ctx.Analysis.ResolveBaseType(slotType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var slotBase }
        && ConversionLattice.Governs(slotBase, slotBase)
        && !(UnwrapExpr(value) is BoundList && slotBase == "Bytes")
            ? ReadType(value, ctx) is { } bound
                ? HirReader.AggregateName(bound, ctx.Analysis) is { } aggregate
                    ? AliasNameOf(bound, value, ctx) ?? aggregate
                    : null
                : BuildsList(UnwrapExpr(value)) ? "List" : null
            : null;

    private static string? AliasNameOf(BoundType bound, BoundExpr value, Context ctx) =>
        bound.Identity is BoundTypeIdentity.Declared
        && HirReader.NameHere(bound, UnwrapExpr(value).Syntax, ctx.Analysis) is { } name
        && ctx.Analysis.IsAliasName(name)
            ? name
            : null;

    private static bool ReportIfStoredElementMismatch(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        if (requiredType.Bind(ctx.Analysis) is not { } slotType
            || ReadType(value, ctx) is not { } valueType)
        {
            return false;
        }
        var unwrapped = UnwrapExpr(value);
        var where = source is null ? "here" : $"here by {source}";
        if (ctx.Analysis.ResolveBaseType(slotType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Result" } container
            && ctx.Analysis.ResolveBaseType(valueType)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var scalar }, TypeArguments.Count: 0 }
            && ConversionLattice.Governs(scalar, scalar))
        {
            var noun = container.Name.ToLowerInvariant();
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: {TypeProse.Describe(scalar)} is not a {noun}, "
                + $"and this language defines no conversion between them. Write a {noun}, or declare the slot as "
                + $"{TypeProse.Describe(valueType.Name.Format())}.",
                DiagnosticSeverity.Error,
                unwrapped.Location));
            return true;
        }
        if (StoredScalars(valueType, slotType, ctx) is not var (mismatch, code))
            return false;
        var slotContainer = ctx.Analysis.ResolveBaseType(slotType)?.Base.Name.Format() ?? slotType.Name.Format();
        ctx.Diagnostics.Add(new Diagnostic(
            code,
            $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
            + $"`{slotType.Name.Format()}` slot required {where}: {mismatch} "
            + $"Declare the value as a `{slotContainer}` (a `let` takes an annotation), "
            + $"or declare the slot as a `{valueType.Name.Format()}`.",
            DiagnosticSeverity.Error,
            unwrapped.Location));
        return true;
    }

    private static (string Reason, string Code)? StoredScalars(BoundType value, BoundType slot, Context ctx)
    {
        if (ctx.Analysis.ResolveBaseType(value)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Option" or "Result" } container } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not
                { Identity: BoundTypeIdentity.BuiltIn { Name: var slotContainer } } slotBase
            || container.Name != slotContainer
            || valueBase.TypeArguments.Count == 0
            || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count
            || ConversionLattice.StoredLands(value, slot, ctx.Analysis))
        {
            return null;
        }
        if (container.Name is "Option" or "Result")
        {
            for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            {
                if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueKind, slotKind))
                {
                    var part = container.Name == "Option" ? "payload" : i == 0 ? "success value" : "error";
                    return ($"an {(container.Name == "Option" ? "option" : "result")} converts its {part} only "
                        + $"within one kind, and `{valueKind}` does not fill `{slotKind}` there: one is a container "
                        + "and the other is not.", DiagnosticCodes.ScalarSlotTypeMismatch);
                }
            }
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
        {
            var part = container.Name == "List" ? "element" : i == 0 ? "key" : "value";
            var head = $"a {container.Name.ToLowerInvariant()} converts its {part}s one by one, and ";
            if (DifferingScalars(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueScalar, slotScalar, aliases))
            {
                return aliases
                    ? (head + AliasElement(valueScalar, slotScalar, part), DiagnosticCodes.DeclaredTypeMismatch)
                    : (head + $"{TypeProse.Describe(valueScalar)} {part} does not convert to {TypeProse.Describe(slotScalar)} one.",
                        DiagnosticCodes.ScalarSlotTypeMismatch);
            }
            if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx) is var (valueKind, slotKind))
            {
                return (head + $"`{valueKind}` {part}s do not fill `{slotKind}` {part}s: one is a container and the other is not.",
                    DiagnosticCodes.ScalarSlotTypeMismatch);
            }
        }
        return null;
    }

    private static (string Value, string Slot)? DifferingKinds(BoundType value, BoundType slot, Context ctx, int depth = 0)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16)
            return null;
        if (ctx.Analysis.ResolveBaseType(value)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueName } } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotName } } slotBase)
        {
            return null;
        }
        var valueContainer = valueName is "List" or "Option" or "Map" or "Result" && valueBase.TypeArguments.Count > 0;
        var slotContainer = slotName is "List" or "Option" or "Map" or "Result" && slotBase.TypeArguments.Count > 0;
        if (valueContainer != slotContainer)
        {
            var scalar = valueContainer ? slotName : valueName;
            return ConversionLattice.Governs(scalar, scalar) ? (value.Name.Format(), slot.Name.Format()) : null;
        }
        if (!valueContainer || valueName != slotName || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
            return null;
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (DifferingKinds(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx, depth + 1) is { } pair)
                return pair;
        return null;
    }

    private static (string Value, string Slot, bool Aliases)? DifferingScalars(BoundType value, BoundType slot, Context ctx, int depth = 0)
    {
        if (ModuleAnalysis.SameType(value, slot) || depth > 16)
            return null;
        if (ctx.Analysis.ResolveBaseType(value)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var valueName } } valueBase
            || ctx.Analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotName } } slotBase)
        {
            return null;
        }
        if (valueBase.TypeArguments.Count == 0 && slotBase.TypeArguments.Count == 0)
        {
            if (!IsTheBuiltInItself(valueName, ctx)
                || !IsTheBuiltInItself(slotName, ctx)
                || !ConversionLattice.Governs(valueName, slotName)
                || ConversionLattice.Between(value, slot, ctx.Analysis) is not null)
                return null;
            if (!ConversionLattice.Accepts(valueName, slotName))
                return (valueName, slotName, false);
            return string.Equals(valueName, slotName, StringComparison.Ordinal)
                ? null
                : (value.Name.Format(), slot.Name.Format(), true);
        }
        if (valueName is not ("List" or "Option" or "Map" or "Result")
            || valueName != slotName
            || valueBase.TypeArguments.Count != slotBase.TypeArguments.Count)
        {
            return null;
        }
        for (var i = 0; i < valueBase.TypeArguments.Count; i++)
            if (DifferingScalars(valueBase.TypeArguments[i], slotBase.TypeArguments[i], ctx, depth + 1) is { } pair)
                return pair;
        return null;
    }

    private static string AliasElement(string value, string slot, string part) =>
        $"a `{value}` {part} does not convert to a `{slot}` one: an alias converts to its base, never to another alias.";

    private static void ReportIfOptionPayloadMismatch(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        if (requiredType.Bind(ctx.Analysis) is not { } slotType)
            return;
        var unwrapped = UnwrapExpr(value);
        var where = source is null ? "here" : $"here by {source}";
        if (unwrapped is BoundSome some
            && ConstantPayloadMismatch(some, slotType, ctx) is { } mismatch)
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.ScalarSlotTypeMismatch,
                $"`{some.Spelling}` cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: "
                + TypeProse.PayloadRemedy(mismatch.ValueBase, mismatch.SlotBase) + ".",
                DiagnosticSeverity.Error,
                unwrapped.Location));
            return;
        }
        if (ReadType(unwrapped, ctx) is not { } valueType)
            return;
        if (StoredScalars(valueType, slotType, ctx) is var (kinds, kindsCode))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                kindsCode,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: {kinds} Declare the value as "
                + $"`{slotType.Name.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Name.Format()}`.",
                DiagnosticSeverity.Error,
                unwrapped.Location));
            return;
        }
        var valuePayload = valueType;
        var slotPayload = slotType;
        var peeled = new List<(BoundType Value, BoundType Slot)>();
        while (OptionPayload(ctx.Analysis.ResolveBaseType(valuePayload)?.Base ?? valuePayload) is { } innerValue
               && OptionPayload(ctx.Analysis.ResolveBaseType(slotPayload)?.Base ?? slotPayload) is { } innerSlot)
        {
            if (peeled.Any(pair => ModuleAnalysis.SameType(pair.Value, valuePayload)
                                   && ModuleAnalysis.SameType(pair.Slot, slotPayload)))
                return;
            peeled.Add((valuePayload, slotPayload));
            valuePayload = innerValue;
            slotPayload = innerSlot;
        }
        // Stored containers follow the same rule beneath Option layers.
        if (StoredScalars(valuePayload, slotPayload, ctx) is var (stored, storedCode))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                storedCode,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: {stored} Declare the value as "
                + $"`{slotType.Name.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Name.Format()}`.",
                DiagnosticSeverity.Error,
                unwrapped.Location));
            return;
        }
        if (DifferingScalars(valuePayload, slotPayload, ctx) is (var valueAlias, var slotAlias, true))
        {
            ctx.Diagnostics.Add(new Diagnostic(
                DiagnosticCodes.DeclaredTypeMismatch,
                $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
                + $"`{slotType.Name.Format()}` slot required {where}: an option converts its payload, and "
                + AliasElement(valueAlias, slotAlias, "payload") + " Declare the value as "
                + $"`{slotType.Name.Format()}` (a `let` takes an annotation), "
                + $"or declare the slot as `{valueType.Name.Format()}`.",
                DiagnosticSeverity.Error,
                unwrapped.Location));
            return;
        }
        var isSome = unwrapped is BoundSome;
        if ((isSome ? slotPayload : ctx.Analysis.ResolveBaseType(slotPayload)?.Base)
                is not { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
            || isSome && valuePayload.Identity is not BoundTypeIdentity.BuiltIn
            || ctx.Analysis.ResolveBaseType(valuePayload)?.Base.TypeArguments.Count != 0
            || DifferingScalars(valuePayload, slotPayload, ctx) is not (var valueBase, var slotBase, false))
            return;

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.ScalarSlotTypeMismatch,
            $"{TypeProse.DescribeCapitalised(valueType.Name.Format())} cannot fill the "
            + $"`{slotType.Name.Format()}` slot required {where}: "
            + TypeProse.PayloadRemedy(valueBase, slotBase) + ".",
            DiagnosticSeverity.Error,
            unwrapped.Location));
    }

    private static (string ValueBase, string SlotBase)? ConstantPayloadMismatch(
        BoundSome some, BoundType slot, Context ctx)
    {
        if (OptionPayload(slot) is not { } payload)
            return null;
        if (UnwrapExpr(some.Value) is BoundSome inner)
            return ConstantPayloadMismatch(inner, payload, ctx);
        if (!IsConstant(some.Value)
            || payload is not { Identity: BoundTypeIdentity.BuiltIn { Name: var slotBase }, TypeArguments.Count: 0 }
            || !IsTheBuiltInItself(slotBase, ctx)
            || TargetTypesToItsSlot(some.Value, slotBase))
        {
            return null;
        }
        return ValueType(some.Value, ctx) is { } valueBase && ConversionLattice.Governs(valueBase, slotBase)
            ? (valueBase, slotBase)
            : null;
    }

    private static BoundType? OptionPayload(BoundType type) =>
        type is { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] }
            ? payload
            : null;

    private sealed record Scopes(
        IReadOnlyDictionary<string, string> Scope,
        IReadOnlyDictionary<string, WrittenType> Types,
        IReadOnlyDictionary<string, BoundType> BoundTypes,
        ISet<string>? Binders)
    {
        public static Scopes At(BoundNode node, Context ctx)
        {
            if (ctx.RetypedScopes.TryGetValue(node.Syntax, out var retyped))
                return retyped;
            if (ctx.IsForeignContext)
                return new Scopes(EmptyScope, NoTypes, NoBoundTypes, null);
            if (ctx.Hir.ScopeAt(node) is { } boundScope)
                return new Scopes(ctx.ScopeNamesOf(boundScope), boundScope.Types, boundScope.BoundTypes, boundScope.Binders);
            return new Scopes(ctx.RootScope, NoTypes, NoBoundTypes, null);
        }
    }

    private static List<string>? SelfFieldPath(BoundExpr expr)
    {
        var unwrapped = UnwrapExpr(expr);
        if (unwrapped is BoundFieldReference { WrittenWithSelf: true, Name: var fieldName })
            return [fieldName];
        if (unwrapped is BoundPath { Parts.Length: >= 2 } path && path.Parts[0] == "self")
            return [.. path.Parts.Skip(1)];
        if (unwrapped is BoundMemberAccess member && SelfFieldPath(member.Object) is { } prefix)
        {
            prefix.Add(member.Member);
            return prefix;
        }
        return null;
    }

    private static BoundType? SelfFieldType(List<string> path, BoundExpr expr, Context ctx)
    {
        var scope = ctx.Hir.ScopeAt(expr);
        if (scope is null || scope.Types.ContainsKey("self") || scope.BoundTypes.ContainsKey("self"))
            return null;
        var current = scope.BoundTypes.TryGetValue(path[0], out var bound) ? bound
            : scope.Types.TryGetValue(path[0], out var written) ? ctx.Analysis.BindType(written)
            : null;
        for (var i = 1; i < path.Count && current is not null; i++)
            current = ctx.Hir.MemberTypeOf(current, path[i]);
        return current;
    }

    private static BoundType? ReadType(BoundExpr expr, Context ctx)
    {
        if (expr is BoundPresentRead { Type: { } presentType })
            return presentType;
        var unwrapped = UnwrapExpr(expr);
        if (ctx.RetypedScopes.TryGetValue(unwrapped.Syntax, out var retyped))
            return HirReader.After.Read(
                unwrapped.Syntax, retyped.Scope, retyped.Types, retyped.BoundTypes, ctx.Analysis, retyped.Binders);
        if (ctx.IsForeignContext)
            return HirReader.After.Read(
                unwrapped.Syntax, EmptyScope, NoTypes, NoBoundTypes, ctx.Analysis, null);
        if (unwrapped.Type is { } direct)
            return direct;
        if (SelfFieldPath(unwrapped) is { } selfPath && SelfFieldType(selfPath, unwrapped, ctx) is { } selfType)
            return selfType;
        if (ctx.Hir.Facts.TryGetType(unwrapped.Syntax, out var recorded))
            return recorded;
        var scopes = Scopes.At(unwrapped, ctx);
        return HirReader.After.Read(
            unwrapped.Syntax, scopes.Scope, scopes.Types, scopes.BoundTypes, ctx.Analysis, scopes.Binders);
    }

    private static string? TypeNameOf(BoundExpr value, Context ctx)
    {
        var unwrapped = UnwrapExpr(value);
        if (ctx.RetypedScopes.TryGetValue(unwrapped.Syntax, out var retyped))
            return HirReader.After.TypeNameOf(unwrapped.Syntax, retyped.Scope, ctx.Analysis);
        if (ctx.IsForeignContext)
            return HirReader.After.TypeNameOf(unwrapped.Syntax, EmptyScope, ctx.Analysis);
        if (SelfFieldPath(unwrapped) is null && unwrapped.Type is { } bound)
            return HirReader.NameHere(bound, unwrapped.Syntax, ctx.Analysis);
        return HirReader.After.TypeNameOf(unwrapped.Syntax, Scopes.At(unwrapped, ctx).Scope, ctx.Analysis);
    }

    private static string? TableBase(BoundExpr node, Context ctx) =>
        ReadType(node, ctx) is { } bound
        && ctx.Analysis.ResolveBaseType(bound)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } }
            ? name
            : null;

    private static string? ValueType(BoundExpr value, Context ctx) =>
        UnwrapExpr(value) is BoundBinary { Operator: "+" or "-" or "*" } or BoundUnary { Operator: "-" }
            ? TableBase(value, ctx)
            : TypeNameOf(value, ctx) ?? IntrinsicResultType(value, ctx);

    private static string? IntrinsicResultType(BoundExpr value, Context ctx)
    {
        var unwrapped = UnwrapExpr(value);
        var target = unwrapped is BoundCall call ? UnwrapExpr(call.Callee) : unwrapped;
        var member = target.WrittenMemberAccess is (_, var m) ? m
            : target.WrittenPath is { Count: >= 2 } path ? path[path.Count - 1]
            : null;
        if (member is null || !IntrinsicMemberCalls.IsReserved(member))
            return null;
        var typed = unwrapped is BoundCall { Arguments.Length: 0 } && IntrinsicMemberCalls.ZeroArgument(member)
            ? target
            : unwrapped;
        return ReadType(typed, ctx)?.Identity is BoundTypeIdentity.BuiltIn builtIn
            ? builtIn.Name
            : null;
    }

    private static string? HostJoinedLetType(BoundExpr value, Context ctx)
    {
        var unwrapped = UnwrapExpr(value);
        if (unwrapped is not BoundLocalReference { Symbol: BoundLocalSymbol { Declaration: var letStmt } }
            || ctx.Hir.Node(letStmt) is not BoundLet { Annotation: null, Value: var bound }
            || !IsBranching(UnwrapExpr(bound)))
        {
            return null;
        }
        if (AllResultsFoldWholeNumber(bound))
            return "Integer";
        string? widest = null;
        foreach (var leaf in BranchLeaves(bound))
        {
            var type = LeafType(leaf);
            if (type is null || !ConversionLattice.IsNumeric(type))
                return null;
            if (widest is null || !ConversionLattice.Accepts(type, widest))
                widest = type;
        }
        return widest;

        string? LeafType(BoundExpr leaf)
        {
            if (FoldWholeNumber(leaf) is not null)
                return "Integer";
            // Division and rounding retain the shared table's Rational type.
            if (HoldsDivisionOrRounding(leaf))
                return TableBase(leaf, ctx);
            return ValueType(leaf, ctx);
        }
    }

    private static bool HoldsDivisionOrRounding(BoundExpr value) =>
        BranchLeaves(value).Any(HasDivisionOrRounding);

    private static bool HasDivisionOrRounding(BoundExpr expr) => UnwrapExpr(expr) switch
    {
        BoundRounded or BoundBinary { Operator: "/" } => true,
        BoundBinary { Operator: "+" or "-" or "*" } binary =>
            HasDivisionOrRounding(binary.Left) || HasDivisionOrRounding(binary.Right),
        BoundUnary { Operator: "-" } negation => HasDivisionOrRounding(negation.Operand),
        _ => false,
    };

    private static bool ReportIfNarrowing(
        BoundExpr value, ScopeType requiredType, Context ctx, string? source)
    {
        var unwrapped = UnwrapExpr(value);
        if (ctx.Analysis.BaseTypeName(requiredType) != "Integer")
            return false;
        if (ClassifyExpr(unwrapped, ctx) != "Rational")
            return false;
        if (!ContainsPlainDivision(unwrapped))
            return false;

        var where = source is null ? "here" : $"here by {source}";

        ctx.Diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DivisionResultRequiresExactConversion,
            $"this division produces a Rational, but a value of type '{requiredType.Format()}' is " +
            $"required {where}; `/` never truncates, so the narrowing must be explicit",
            DiagnosticSeverity.Error,
            unwrapped.Location)
        {
            Help = ctx.Surface switch
            {
                Surface.Forall => ForallHelp,
                _ => ExecutableHelp,
            },
        });
        return true;
    }

    private const string ExecutableHelp =
        "select any required grid, then use `.toIntegerExact()`; rounding retains Rational";

    private const string ForallHelp = ExecutableHelp;

    private static string? ClassifyExpr(BoundExpr node, Context ctx) => TableBase(node, ctx);

    private static bool ContainsPlainDivision(BoundExpr node) => UnwrapExpr(node) switch
    {
        BoundBinary { Operator: "/" } => true,
        BoundBinary { Operator: "+" or "-" or "*" } bin =>
            ContainsPlainDivision(bin.Left) || ContainsPlainDivision(bin.Right),
        BoundUnary { Operator: "-" } neg => ContainsPlainDivision(neg.Operand),
        _ => false,
    };
}
