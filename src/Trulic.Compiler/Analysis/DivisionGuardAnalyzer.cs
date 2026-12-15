using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;

namespace Trulic.Compiler.Analysis;

public static class DivisionGuardAnalyzer
{
    private static readonly IReadOnlyDictionary<string, string> EmptyScope =
        new Dictionary<string, string>(0, StringComparer.Ordinal);

    public static IReadOnlyList<Diagnostic> Analyze(ParsedModule module) =>
        Analyze(module, new[] { module });

    public static IReadOnlyList<Diagnostic> Analyze(
        ParsedModule module, IReadOnlyList<ParsedModule> allModules)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (allModules is null) throw new ArgumentNullException(nameof(allModules));
        return Analyze(HirBinder.Bind(module, allModules));
    }

    internal static IReadOnlyList<Diagnostic> Analyze(ParsedModule module, ModuleAnalysis analysis)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (analysis is null) throw new ArgumentNullException(nameof(analysis));
        return Analyze(HirBinder.BindOver(module, analysis));
    }

    internal static IReadOnlyList<Diagnostic> Analyze(BoundModule hir)
    {
        if (hir is null) throw new ArgumentNullException(nameof(hir));

        var diagnostics = new List<Diagnostic>();
        var analysis = hir.Analysis;
        var codeRoots = new Dictionary<SyntaxNode, CodeRoot>(ByIdentity.Instance);
        foreach (var codeRoot in CodeRootEnumerator.Enumerate(analysis.Module, analysis.BuiltOver, boundaryParser: true))
            if (!codeRoots.ContainsKey(codeRoot.Node.Node))
                codeRoots[codeRoot.Node.Node] = codeRoot;

        foreach (var (root, defaultScope) in HirRoots(hir))
        {
            var hasCodeRoot = codeRoots.TryGetValue(root.Syntax, out var codeRoot);
            var rootScope = hasCodeRoot ? codeRoot.Scope : defaultScope;
            // Where no `self` is in scope, a transition reads `self.Field` as the field `Field`: a guard and a divisor
            // then name the same read whether either writes it through `self` or by the field's name.
            var byName = !rootScope.ContainsKey("self");
            var entryFacts = hasCodeRoot ? EntryFacts(codeRoot, hir) : [];
            WalkBound(root, entryFacts, hir.ScopeAt(root), hir, rootScope, byName, diagnostics);
        }
        return diagnostics;
    }

    private static List<BoundExpr> EntryFacts(CodeRoot codeRoot, BoundModule hir)
    {
        var facts = new List<BoundExpr>();
        if (codeRoot.Types is { } types)
        {
            foreach (var input in types)
            {
                foreach (var check in hir.Analysis.AliasChecksOf(input.Value))
                {
                    var boundCondition = hir.CheckOf(check).Condition;
                    foreach (var fact in GuardFlow.FactsOf(boundCondition))
                        if (AsInput(fact, input.Key) is { } stated)
                            facts.Add(stated);
                }
            }
        }
        foreach (var guard in codeRoot.InitialGuards)
        {
            var boundGuard = hir.Bind(guard.Node.Node);
            facts.AddRange(guard.Negated ? GuardFlow.FactsOfNegated(boundGuard) : GuardFlow.FactsOf(boundGuard));
        }
        return facts;
    }

    private static BoundExpr? AsInput(BoundExpr fact, string name) => HirBinder.Unwrap(fact) switch
    {
        BoundReference { Name: "value", SelfObject: null } id and not BoundFieldReference { WrittenWithSelf: true } =>
            new BoundParameterReference(Synthesis.NoSyntax, id.Type, name, null)
            {
                Synthesized = true,
                SynthesizedAt = id.Location,
            },
        BoundLiteral literal => literal,
        BoundUnary unary => AsInput(unary.Operand, name) is { } operand ? unary with { Operand = operand } : null,
        BoundBinary binary => AsInput(binary.Left, name) is { } left && AsInput(binary.Right, name) is { } right
            ? binary with { Left = left, Right = right }
            : null,
        _ => null,
    };

    private static IEnumerable<(BoundNode Root, IReadOnlyDictionary<string, string> DefaultScope)> HirRoots(BoundModule hir)
    {
        foreach (var decl in hir.Declarations)
        {
            switch (decl)
            {
                case BoundFunctionDecl fn:
                    if (fn.Body is { } body)
                        yield return (body, EmptyScope);
                    foreach (var check in fn.Checks)
                    {
                        yield return (check.Condition, EmptyScope);
                        yield return (check.Rejects, EmptyScope);
                    }
                    foreach (var verify in fn.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return (root, EmptyScope);
                    foreach (var forall in fn.Forall)
                    {
                        var forallScope = ForallScope(forall);
                        if (forall.Where is { } where)
                            yield return (where, forallScope);
                        foreach (var row in forall.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return (root, forallScope);
                    }
                    foreach (var param in fn.Parameters)
                        foreach (var root in TagRoots(param.Tags))
                            yield return (root, EmptyScope);
                    break;

                case BoundRecordDecl record:
                    foreach (var check in record.Checks)
                    {
                        yield return (check.Condition, EmptyScope);
                        yield return (check.Rejects, EmptyScope);
                    }
                    if (record.Transitions is { } recordTransitions)
                        foreach (var root in TransitionRoots(recordTransitions))
                            yield return root;
                    foreach (var example in record.Examples)
                        foreach (var field in example.Fields)
                            yield return (field.Value, EmptyScope);
                    foreach (var field in record.Fields)
                        foreach (var root in TagRoots(field.Tags))
                            yield return (root, EmptyScope);
                    break;

                case BoundUnionDecl { Transitions: { } unionTransitions }:
                    foreach (var root in TransitionRoots(unionTransitions))
                        yield return root;
                    break;

                case BoundTypeAliasDecl alias:
                    foreach (var check in alias.Checks)
                    {
                        yield return (check.Condition, EmptyScope);
                        yield return (check.Rejects, EmptyScope);
                    }
                    foreach (var verify in alias.Verify)
                        foreach (var row in verify.Rows)
                            foreach (var root in RowRoots(row, wholeRecord: false))
                                yield return (root, EmptyScope);
                    break;
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ForallScope(BoundForall forall)
    {
        if (forall.Bindings.Length == 0)
            return EmptyScope;
        var scope = new Dictionary<string, string>(forall.Bindings.Length, StringComparer.Ordinal);
        foreach (var binding in forall.Bindings)
            scope[binding.Name] = binding.Type?.Name.Head ?? binding.Declared?.Head ?? "";
        return scope;
    }

    private static IEnumerable<(BoundNode Root, IReadOnlyDictionary<string, string> DefaultScope)> TransitionRoots(
        BoundTransitions transitions)
    {
        if (transitions.InitRecord is { } initFields)
            foreach (var field in initFields)
                yield return (field.Value, EmptyScope);

        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
                foreach (var root in ArrowRoots(arrow))
                    yield return (root, EmptyScope);
            if (entry.Clauses is { } clauses)
                foreach (var root in ArrowRoots(clauses))
                    yield return (root, EmptyScope);
            if (entry.OtherwiseRejects is { } otherwise)
                yield return (otherwise, EmptyScope);
        }

        foreach (var group in transitions.Handles)
        {
            foreach (var fact in group.Facts)
            {
                foreach (var arrow in fact.Arrows)
                    foreach (var root in ArrowRoots(arrow))
                        yield return (root, EmptyScope);
                if (fact.OtherwiseRejects is { } otherwise)
                    yield return (otherwise, EmptyScope);
            }
        }

        foreach (var verify in transitions.Verify)
            foreach (var row in verify.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord))
                    yield return (root, EmptyScope);

        foreach (var forall in transitions.Forall)
        {
            var forallScope = ForallScope(forall);
            if (forall.Where is { } where)
                yield return (where, forallScope);
            foreach (var row in forall.Rows)
                foreach (var root in RowRoots(row, transitions.WholeRecord))
                    yield return (root, forallScope);
        }

        foreach (var entry in transitions.Entries)
            foreach (var param in entry.Parameters)
                foreach (var root in TagRoots(param.Tags))
                    yield return (root, EmptyScope);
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
        foreach (var update in arrow.Updates)
            yield return update.Value;
    }

    private static IEnumerable<BoundNode> RowRoots(BoundVerifyRow row, bool wholeRecord)
    {
        var skipFromState = wholeRecord && row.HasFromState;
        for (var i = 0; i < row.Inputs.Length; i++)
        {
            if (skipFromState && i == 1)
                continue;
            yield return row.Inputs[i].Value;
        }

        var expected = row.Expectation;
        if (expected.Equality is { } eq)
            yield return eq;
        if (expected.Rejects is { } rej)
            yield return rej;
        if (expected.Emits is { } emits)
            foreach (var emitted in emits)
                yield return emitted;
        if (expected.PatternItems is { } items)
        {
            foreach (var item in items)
            {
                if (item.Field is { } field)
                    yield return field;
                if (item.Predicate is { } predicate)
                    yield return predicate;
            }
        }
        if (expected.TaggedWith is { } tags)
            foreach (var root in TagRoots(tags))
                yield return root;
    }

    private static IEnumerable<BoundNode> TagRoots(IEnumerable<BoundTag> tags)
    {
        foreach (var tag in tags)
            foreach (var arg in tag.Arguments)
                yield return arg.Value;
    }

    private static void WalkBound(
        BoundNode node,
        IReadOnlyList<BoundExpr> facts,
        BoundScope? scope,
        BoundModule hir,
        IReadOnlyDictionary<string, string> rootScope,
        bool byName,
        List<Diagnostic> diagnostics)
    {
        if (node is BoundConversion conv)
        {
            WalkBound(conv.Operand, facts, scope, hir, rootScope, byName, diagnostics);
            return;
        }
        if (node is BoundLanding landing)
        {
            WalkBound(landing.Operand, facts, scope, hir, rootScope, byName, diagnostics);
            return;
        }
        if (node is BoundPresentRead present)
        {
            WalkBound(present.Operand, facts, scope, hir, rootScope, byName, diagnostics);
            return;
        }

        var currentScope = hir.ScopeAt(node) ?? scope;

        switch (node)
        {
            case BoundBlock block:
                WalkBoundBlock(block, facts, currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundConditional ife:
                WalkBound(ife.Condition, facts, currentScope, hir, rootScope, byName, diagnostics);
                WalkBound(ife.Then, GuardFlow.Concat(facts, GuardFlow.FactsOf(ife.Condition)), currentScope, hir, rootScope, byName, diagnostics);
                WalkBound(ife.Else, GuardFlow.Concat(facts, GuardFlow.FactsOfNegated(ife.Condition)), currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundMatch match:
                WalkBound(match.Subject, facts, currentScope, hir, rootScope, byName, diagnostics);
                foreach (var arm in match.Arms)
                {
                    WalkPattern(arm.Pattern, facts, hir, rootScope, byName, diagnostics);
                    var inside = DropShadowed(facts, arm.Pattern.Binders.Select(b => b.Name), byName);
                    if (arm.Guard is { } guard)
                    {
                        WalkBound(guard, inside, currentScope, hir, rootScope, byName, diagnostics);
                        WalkBound(arm.Body, GuardFlow.Concat(inside, GuardFlow.FactsOf(guard)), currentScope, hir, rootScope, byName, diagnostics);
                    }
                    else
                    {
                        WalkBound(arm.Body, inside, currentScope, hir, rootScope, byName, diagnostics);
                    }
                }
                return;
            case BoundTable table:
                foreach (var input in table.Inputs)
                    WalkBound(input, facts, currentScope, hir, rootScope, byName, diagnostics);
                foreach (var row in table.Rows)
                {
                    foreach (var pattern in row.Patterns)
                        WalkPattern(pattern, facts, hir, rootScope, byName, diagnostics);
                    var bound = row.Patterns.SelectMany(p => p.Binders.Select(b => b.Name));
                    WalkBound(row.Result, DropShadowed(facts, bound, byName), currentScope, hir, rootScope, byName, diagnostics);
                }
                return;
            case BoundLambda lambda:
                WalkBound(lambda.Body, DropShadowed(facts, [lambda.Parameter], byName), currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundBinary { Operator: "&&" } conj:
                WalkBound(conj.Left, facts, currentScope, hir, rootScope, byName, diagnostics);
                WalkBound(conj.Right, GuardFlow.Concat(facts, GuardFlow.FactsOf(conj.Left)), currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundBinary { Operator: "||" } disj:
                WalkBound(disj.Left, facts, currentScope, hir, rootScope, byName, diagnostics);
                WalkBound(disj.Right, GuardFlow.Concat(facts, GuardFlow.FactsOfNegated(disj.Left)), currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundLet let:
                WalkBound(let.Value, facts, currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundReturn ret:
                WalkBound(ret.Value, facts, currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundReject rej:
                WalkBound(rej.Error, facts, currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundEmit emit:
                WalkBound(emit.Event, facts, currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundExpressionStatement es:
                WalkBound(es.Expression, facts, currentScope, hir, rootScope, byName, diagnostics);
                return;
            case BoundIf ifs:
                WalkBound(ifs.Condition, facts, currentScope, hir, rootScope, byName, diagnostics);
                WalkBoundBlock(ifs.Then, GuardFlow.Concat(facts, GuardFlow.FactsOf(ifs.Condition)), currentScope, hir, rootScope, byName, diagnostics);
                if (ifs.Else is { } elseBlock)
                    WalkBoundBlock(elseBlock, GuardFlow.Concat(facts, GuardFlow.FactsOfNegated(ifs.Condition)), currentScope, hir, rootScope, byName, diagnostics);
                return;
            default:
                foreach (var child in HirWalk.EvaluatedChildren(node))
                    WalkBound(child, facts, currentScope, hir, rootScope, byName, diagnostics);
                break;
        }

        if (TryGetDivisorBound(node, out var divisor, out var isRemainder, byName))
            CheckDivisor(node, divisor, isRemainder, facts, currentScope, hir, rootScope, byName, diagnostics);
    }

    private static void WalkBoundBlock(
        BoundBlock block,
        IReadOnlyList<BoundExpr> facts,
        BoundScope? scope,
        BoundModule hir,
        IReadOnlyDictionary<string, string> rootScope,
        bool byName,
        List<Diagnostic> diagnostics)
    {
        var current = new List<BoundExpr>(facts);
        foreach (var stmt in block.Statements)
        {
            WalkBound(stmt, current, scope, hir, rootScope, byName, diagnostics);

            if (stmt is BoundIf { Else: null } guard && Diverges(guard.Then))
                current.AddRange(GuardFlow.FactsOfNegated(guard.Condition));

            if (stmt is BoundLet let)
                current = new List<BoundExpr>(DropShadowed(current, [let.Name], byName));
        }

        if (block.Result is { } result)
            WalkBound(result, current, scope, hir, rootScope, byName, diagnostics);
    }

    // A pattern is read as written; only the facts that hold at it read `self.Field` by the field's name.
    private static void WalkPattern(
        BoundPattern pattern,
        IReadOnlyList<BoundExpr> facts,
        BoundModule hir,
        IReadOnlyDictionary<string, string> rootScope,
        bool byName,
        List<Diagnostic> diagnostics)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(pattern))
        {
            if (node is BoundConversion or BoundLanding or BoundPresentRead)
                continue;
            if (!TryGetDivisorBound(node, out var divisor, out var isRemainder, selfFieldsByName: false))
                continue;
            if (isRemainder && node is BoundCall call
                && call.WrittenCallPath is { Count: > 0 } path
                && !rootScope.ContainsKey(path[0]))
                continue;
            if (RootNameIsKnownNonNumeric(divisor, rootScope))
                continue;
            if (ProvesNonZero(divisor, facts, factByName: byName, divisorByName: false))
                continue;
            Report(divisor, byName: false, hir, diagnostics);
        }
    }

    private static bool TryGetDivisorBound(
        BoundNode node, out BoundExpr divisor, out bool isRemainder, bool selfFieldsByName)
    {
        if (node is BoundBinary { Operator: "/" } div)
        {
            divisor = div.Right;
            isRemainder = false;
            return true;
        }
        if (node is BoundCall { Arguments.Length: 1 } call
            && RemainderCalleeNameBound(call.Callee, selfFieldsByName) is not null)
        {
            divisor = call.Arguments[0];
            isRemainder = true;
            return true;
        }
        divisor = null!;
        isRemainder = false;
        return false;
    }

    private static string? RemainderCalleeNameBound(BoundExpr callee, bool selfFieldsByName) =>
        HirBinder.Unwrap(callee) switch
        {
            BoundMemberAccess { Member: "mod" or "rem" } member => member.Member,
            BoundPath { Parts.Length: >= 2 } path when path.Parts[^1] is "mod" or "rem" => path.Parts[^1],
            BoundFieldReference { WrittenWithSelf: true, Name: "mod" or "rem" } selfField when !selfFieldsByName => selfField.Name,
            BoundReference { SelfObject: not null, Name: "mod" or "rem" } selfRef when !selfFieldsByName => selfRef.Name,
            BoundReference selfPath when !selfFieldsByName && selfPath.WrittenPath is ["self", var m] && m is "mod" or "rem" => m,
            _ => null,
        };

    private static void CheckDivisor(
        BoundNode division,
        BoundExpr divisor,
        bool isRemainder,
        IReadOnlyList<BoundExpr> facts,
        BoundScope? scope,
        BoundModule hir,
        IReadOnlyDictionary<string, string> rootScope,
        bool byName,
        List<Diagnostic> diagnostics)
    {
        if (isRemainder && division is BoundCall call && ShouldSkipRemainder(call, scope, hir))
            return;

        if (IsKnownNonNumeric(divisor, byName, rootScope, hir.Analysis))
            return;

        if (ProvesNonZero(divisor, facts, factByName: byName, divisorByName: byName))
            return;

        Report(divisor, byName, hir, diagnostics);
    }

    private static bool ShouldSkipRemainder(BoundCall call, BoundScope? scope, BoundModule hir)
    {
        var analysis = hir.Analysis;
        var callee = HirBinder.Unwrap(call.Callee);
        var memberName = RemainderCalleeNameBound(callee, selfFieldsByName: false);
        if (memberName is null)
            return true;

        if (call.Target is BoundDeclarationSymbol or BoundVariantSymbol)
            return true;

        BoundType? receiver;
        switch (callee)
        {
            case BoundMemberAccess member:
                receiver = call.ReceiverType ?? ReceiverTypeOf(member.Object, scope, hir);
                break;
            case BoundPath { Parts.Length: >= 2 } path:
                if (!PathHeadsAValue(path, scope, hir))
                    return true;
                receiver = call.ReceiverType ?? PathPrefixType(path, path.Parts.Length - 1, scope, hir);
                break;
            case BoundFieldReference { WrittenWithSelf: true }
                or BoundReference { SelfObject: not null }
                or BoundReference { WrittenPath: ["self", _] }:
                if (scope is null || !HasInScope(scope, "self"))
                    return true;
                receiver = call.ReceiverType ?? NamedType(scope, "self", analysis);
                break;
            default:
                return true;
        }

        if (receiver is not null && analysis.DeclaresMember(receiver, memberName))
            return true;

        var signature = IntrinsicCallSignatures.Named(memberName)
            .FirstOrDefault(candidate => candidate.Arity == call.Arguments.Length);
        if (signature is null)
            return true;

        var resolvedReceiver = receiver is null
            ? null
            : IntrinsicCallSignatures.ResolveReceiver(signature, receiver, analysis);
        if (receiver is not null && resolvedReceiver is null)
            return true;

        if (call.Arguments.Length == 1)
        {
            var arg = HirBinder.Unwrap(call.Arguments[0]);
            var argType = ReceiverTypeOf(arg, scope, hir);
            if (resolvedReceiver is not null)
            {
                var slots = IntrinsicCallSignatures.ArgumentSlots(signature, resolvedReceiver, analysis);
                var slot = slots.Count == 1 ? slots[0] : null;
                if (argType is not null)
                {
                    var conversion = slot is null
                        ? null
                        : ConversionLattice.Spelling(
                            analysis.Facts.ConversionChecked(arg.Syntax, argType, slot)
                            ?? ConversionLattice.Between(argType, slot, analysis), argType, slot, analysis)
                        ?? (arg.View is { } argView && IntrinsicCallSignatures.ConstantSpellsSlot(argView, slot, analysis)
                            ? ConversionLattice.Spelling(Conversion.None.Instance, slot, slot, analysis)
                            : null);
                    if (conversion is null)
                        return true;
                }
                if (slot is not null
                    && IntrinsicCallAnalyzer.BranchArgumentMismatches(arg, slot, analysis).Any())
                    return true;
            }
            else if (argType is not null
                && analysis.ResolveBaseType(argType)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: "Integer" } })
            {
                return true;
            }
        }

        return false;
    }

    private static bool PathHeadsAValue(BoundPath path, BoundScope? scope, BoundModule hir)
    {
        if (path.Head is BoundParameterSymbol or BoundLocalSymbol or BoundLambdaParameterSymbol
            or BoundPatternBinderSymbol or BoundForallBinderSymbol or BoundFieldSymbol or BoundCapabilitySymbol)
            return true;
        if (scope is not null && HasInScope(scope, path.Parts[0]))
            return true;
        if (path.Parts.Length >= 3 && path.Parts[0] == "self"
            && scope is not null && !HasInScope(scope, "self") && HasInScope(scope, path.Parts[1]))
            return true;
        return hir.PathValueRootOf(path) is { } root && root.Parts < path.Parts.Length;
    }

    private static bool HasInScope(BoundScope scope, string name) =>
        scope.Types.ContainsKey(name) || scope.BoundTypes.ContainsKey(name) || scope.Binders.Contains(name);

    private static BoundType? NamedType(BoundScope scope, string name, ModuleAnalysis analysis) =>
        scope.BoundTypes.TryGetValue(name, out var bound) ? bound
        : scope.Types.TryGetValue(name, out var written) ? analysis.BindType(written)
        : null;

    private static BoundType? ReceiverTypeOf(BoundExpr expr, BoundScope? scope, BoundModule hir)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (unwrapped.Type is { } direct)
            return direct;
        if (unwrapped is BoundReference { SelfObject: null } id && scope is not null)
            return NamedType(scope, id.Name, hir.Analysis);
        return null;
    }

    private static BoundType? PathPrefixType(BoundPath path, int index, BoundScope? scope, BoundModule hir)
    {
        if (hir.PathPrefixTypeOf(path, index) is { } known)
            return known;
        if (index == 1)
            return scope is not null ? NamedType(scope, path.Parts[0], hir.Analysis) : null;

        BoundType? current = null;
        var start = 0;
        if (scope is not null && NamedType(scope, path.Parts[0], hir.Analysis) is { } head)
        {
            current = head;
            start = 1;
        }
        else if (path.Parts[0] == "self" && index >= 2 && scope is not null && !HasInScope(scope, "self")
            && NamedType(scope, path.Parts[1], hir.Analysis) is { } selfHead)
        {
            current = selfHead;
            start = 2;
        }
        else if (hir.PathValueRootOf(path) is { } root && root.Parts <= index)
        {
            current = root.Type;
            start = root.Parts;
        }
        for (var i = start; i < index && current is not null; i++)
            current = hir.MemberTypeOf(current, path.Parts[i]);
        return current;
    }

    private static bool IsKnownNonNumeric(
        BoundExpr divisor, bool byName, IReadOnlyDictionary<string, string> rootScope, ModuleAnalysis analysis)
    {
        var unwrapped = HirBinder.Unwrap(divisor);
        if (unwrapped is not BoundReference reference)
            return false;

        var isSelfRead = unwrapped is BoundFieldReference { WrittenWithSelf: true }
            || reference.SelfObject is not null
            || reference.WrittenPath is ["self", _];
        if (isSelfRead && !byName)
            return false;

        var rebound = unwrapped is BoundLocalReference or BoundBinderReference;
        if (unwrapped.Type is { } type)
            return IsGovernedNonNumericType(type, rebound, analysis);

        if (rebound)
            return false;
        return rootScope.TryGetValue(reference.Name, out var declared) && IsGovernedNonNumericName(declared);
    }

    private static bool RootNameIsKnownNonNumeric(BoundExpr divisor, IReadOnlyDictionary<string, string> rootScope)
    {
        var unwrapped = HirBinder.Unwrap(divisor);
        if (unwrapped is not BoundReference reference
            || unwrapped is BoundFieldReference { WrittenWithSelf: true }
            || reference.SelfObject is not null
            || reference.WrittenPath is ["self", _])
            return false;
        return rootScope.TryGetValue(reference.Name, out var declared) && IsGovernedNonNumericName(declared);
    }

    private static bool IsGovernedNonNumericType(BoundType type, bool rebound, ModuleAnalysis analysis)
    {
        if (rebound && IsAggregateBuiltIn(type, analysis))
            return true;
        if (type.Identity is not BoundTypeIdentity.BuiltIn { Name: var name })
            return false;
        return IsGovernedNonNumericName(name);
    }

    private static bool IsAggregateBuiltIn(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
        && (SymbolTable.BuiltInGenericArities.ContainsKey(builtIn.Name) || builtIn.Name == MapEntry.TypeName);

    private static bool IsAggregateName(string? name)
    {
        if (name is null) return false;
        var open = name.IndexOf('<');
        var head = open < 0 ? name : name.Substring(0, open);
        return SymbolTable.BuiltInGenericArities.ContainsKey(head)
            || open > 0 && head == MapEntry.AggregateHead;
    }

    private static bool IsGovernedNonNumericName(string? name) =>
        IsAggregateName(name)
        || name is not null
           && ConversionLattice.Governs(name, name)
           && !ConversionLattice.IsNumeric(name);

    private static void Report(BoundExpr divisor, bool byName, BoundModule hir, List<Diagnostic> diagnostics)
    {
        var unwrapped = HirBinder.Unwrap(divisor);
        var rendered = FormatDivisor(unwrapped, byName, hir);
        var help = unwrapped is BoundConditional { Syntax.Kind: SyntaxKind.TernaryExpression }
            ? $"bind the divisor to a local before dividing and guard it: `let d = {rendered}; if (d == 0) {{ reject MathError.DivideByZero; }}` (then divide by `d`); " +
              "where no statement reaches the division — a lambda body, a decision-table row, an expression-bodied match arm — " +
              "pass the divisor to a non-rejecting helper that handles `d == 0` with a fallback or `Option` (`if (d == 0) { return None; } return Some(n / d);`), or branch on the condition before dividing; " +
              "the rejection carries a variant of your own domain error, and a non-zero literal divisor needs no guard"
            : $"guard it with a precondition such as `check {rendered} != 0 rejects MathError.DivideByZero`, " +
              $"or an early return `if {rendered} == 0 {{ reject MathError.DivideByZero }}` before dividing — " +
              "a block-bodied match arm takes that early return as well; " +
              "where no statement reaches the division — a lambda body, a decision-table row, an " +
              $"expression-bodied match arm — write the guard into the expression, as " +
              $"`if ({rendered} != 0) {{ <the division> }} else {{ ... }}`, or, where the position holds a " +
              $"`Boolean`, as `{rendered} != 0 && <a comparison over the division>`; " +
              "the rejection carries a variant of your own domain error, and a non-zero literal divisor needs no guard";
        diagnostics.Add(new Diagnostic(
            DiagnosticCodes.DivisionByZeroNotGuarded,
            $"divisor `{rendered}` is not guaranteed to be non-zero, so this division can throw at runtime",
            DiagnosticSeverity.Error,
            unwrapped.Location)
        {
            Help = help,
        });
    }

    private static string FormatDivisor(BoundExpr unwrapped, bool byName, BoundModule hir)
    {
        if (!unwrapped.Synthesized && unwrapped.Syntax is { } syntax && !ReferenceEquals(syntax, Synthesis.NoSyntax))
        {
            if (!byName)
                return Formatter.FormatExpressionNode(syntax);
            var prefixes = new List<(int Start, int End)>();
            CollectSelfPrefixes(syntax, prefixes);
            if (prefixes.Count == 0)
                return Formatter.FormatExpressionNode(syntax);
            var text = syntax.Tree.Text;
            var span = syntax.Span;
            var sb = new StringBuilder(span.Length);
            var cursor = span.Start;
            foreach (var (start, end) in prefixes)
            {
                sb.Append(text, cursor, start - cursor);
                cursor = end;
            }
            sb.Append(text, cursor, span.End - cursor);
            return Formatter.FormatExpression(sb.ToString());
        }

        if (byName && HasSelfPrefix(unwrapped))
            return Formatter.FormatExpression(FormatWithoutSelf(unwrapped));
        return Formatter.FormatExpression(Mutation.AstShape.Format(unwrapped));
    }

    private static bool HasSelfPrefix(BoundExpr expr)
    {
        foreach (var node in HirWalk.DescendantsAndSelf(expr))
        {
            if (node is BoundFieldReference { WrittenWithSelf: true }
                || node is BoundPath { Parts: ["self", _, ..] }
                || (node is BoundMemberAccess member && HirBinder.Unwrap(member.Object) is BoundReference { Name: "self" }))
            {
                return true;
            }
        }
        return false;
    }

    private static string FormatWithoutSelf(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (!HasSelfPrefix(unwrapped))
            return Mutation.AstShape.Format(unwrapped);
        return unwrapped switch
        {
            BoundFieldReference { WrittenWithSelf: true } field => field.Name,
            BoundPath { Parts: ["self", _, ..] } path => string.Join(".", path.Parts.Skip(1)),
            BoundMemberAccess member when HirBinder.Unwrap(member.Object) is BoundReference { Name: "self" } => member.Member,
            BoundConditional cond when cond.Syntax.Kind == SyntaxKind.TernaryExpression =>
                $"{FormatWithoutSelf(cond.Condition)} ? {FormatWithoutSelf(cond.Then)} : {FormatWithoutSelf(cond.Else)}",
            BoundConditional cond => $"if ({FormatWithoutSelf(cond.Condition)}) {{ {FormatWithoutSelf(cond.Then)} }} else {{ {FormatWithoutSelf(cond.Else)} }}",
            _ => Mutation.AstShape.Format(StripSelf(unwrapped)),
        };
    }

    private static BoundExpr StripSelf(BoundExpr expr)
    {
        var unwrapped = HirBinder.Unwrap(expr);
        if (!HasSelfPrefix(unwrapped))
            return unwrapped;
        return unwrapped switch
        {
            BoundFieldReference { WrittenWithSelf: true } field =>
                field with { WrittenWithSelf = false, SelfObject = null, Synthesized = true },
            BoundPath { Parts: ["self", _, ..] } path =>
                path with { Parts = path.Parts.RemoveAt(0), Synthesized = true },
            BoundMemberAccess member when HirBinder.Unwrap(member.Object) is BoundReference { Name: "self" } =>
                new BoundFieldReference(Synthesis.NoSyntax, member.Type, member.Member, member.Symbol, WrittenWithSelf: false) { Synthesized = true },
            BoundMemberAccess member => member with { Object = StripSelf(member.Object), Synthesized = true },
            BoundBinary bin => bin with { Left = StripSelf(bin.Left), Right = StripSelf(bin.Right), Synthesized = true },
            BoundUnary unary => unary with { Operand = StripSelf(unary.Operand), Synthesized = true },
            BoundCall call => call with
            {
                Callee = StripSelf(call.Callee),
                Arguments = [.. call.Arguments.Select(StripSelf)],
                Synthesized = true,
            },
            BoundIndex index => index with { Collection = StripSelf(index.Collection), Index = StripSelf(index.Index), Synthesized = true },
            BoundRounded rounded => rounded with
            {
                Operand = StripSelf(rounded.Operand),
                Increment = rounded.Increment is null ? null : StripSelf(rounded.Increment),
                Synthesized = true,
            },
            BoundList list => list with { Elements = [.. list.Elements.Select(StripSelf)], Synthesized = true },
            BoundSome some => some with { Value = StripSelf(some.Value), Synthesized = true },
            BoundLambda lambda => lambda with { Body = StripSelf(lambda.Body), Synthesized = true },
            BoundWith with => with with { Base = StripSelf(with.Base), Updates = [.. with.Updates.Select(StripSelf)], Synthesized = true },
            BoundRecord record => record with { Fields = [.. record.Fields.Select(f => f with { Value = StripSelf(f.Value), Synthesized = true })], Synthesized = true },
            BoundMap map => map with { Entries = [.. map.Entries.Select(e => e with { Key = e.Key is null ? null : StripSelf(e.Key), Value = StripSelf(e.Value), Synthesized = true })], Synthesized = true },
            BoundFieldInit init => init with { Key = init.Key is null ? null : StripSelf(init.Key), Value = StripSelf(init.Value), Synthesized = true },
            _ => unwrapped,
        };
    }

    private static void CollectSelfPrefixes(SyntaxNode node, List<(int Start, int End)> prefixes)
    {
        switch (node.Kind)
        {
            case SyntaxKind.QualifiedNameExpression:
            {
                SyntaxToken? first = null;
                SyntaxToken? dot = null;
                foreach (var token in node.ChildTokens())
                {
                    if (first is null)
                    {
                        first = token;
                        if (token.Kind != TokenKind.Identifier || !string.Equals(token.Value, "self", StringComparison.Ordinal))
                            return;
                    }
                    else if (token.Kind == TokenKind.Dot)
                    {
                        dot = token;
                        break;
                    }
                }
                if (dot is not null)
                    prefixes.Add((node.Span.Start, dot.Span.End));
                return;
            }
            case SyntaxKind.MemberAccessExpression:
            {
                var obj = node.ChildNodes().FirstOrDefault();
                if (obj is not null)
                {
                    var unwrapped = obj;
                    while (unwrapped.Kind == SyntaxKind.ParenthesizedExpression)
                    {
                        var inner = unwrapped.ChildNodes().FirstOrDefault();
                        if (inner is null) break;
                        unwrapped = inner;
                    }
                    if (unwrapped.Kind == SyntaxKind.NameExpression
                        && unwrapped.FirstToken() is { Kind: TokenKind.Identifier, Value: "self" }
                        && node.ChildToken(TokenKind.Dot) is { } dot)
                    {
                        prefixes.Add((node.Span.Start, dot.Span.End));
                        return;
                    }
                }
                break;
            }
        }
        foreach (var child in node.ChildNodes())
            CollectSelfPrefixes(child, prefixes);
    }

    private static bool ProvesNonZero(
        BoundExpr divisor, IReadOnlyList<BoundExpr> facts, bool factByName, bool divisorByName)
    {
        // A non-zero numeric literal (or its negation) divides safely.
        if (AsNumericLiteral(divisor) is { } literal && literal != 0)
            return true;

        return facts.Any(f => FactProvesNonZero(f, divisor, factByName, divisorByName));
    }

    private static bool FactProvesNonZero(
        BoundExpr fact, BoundExpr divisor, bool factByName, bool divisorByName)
    {
        if (HirBinder.Unwrap(fact) is not BoundBinary cmp)
            return false;

        string op;
        Trulic.Runtime.Rational k;
        if (SameExpr(cmp.Left, divisor, factByName, divisorByName) && AsNumericLiteral(cmp.Right) is { } kr)
        {
            op = cmp.Operator;
            k = kr;
        }
        else if (SameExpr(cmp.Right, divisor, factByName, divisorByName) && AsNumericLiteral(cmp.Left) is { } kl)
        {
            op = ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.MirrorComparison(cmp.Operator);
            k = kl;
        }
        else
        {
            return false;
        }

        return ScalarArithmeticPolicy.ScalarArithmeticPolicyFunctions.GuardExcludesZero(op, k.Numerator.Sign);
    }

    private static Trulic.Runtime.Rational? AsNumericLiteral(BoundExpr node)
    {
        node = HirBinder.Unwrap(node);
        if (node is BoundUnary { Operator: "-" } neg && AsNumericLiteral(neg.Operand) is { } inner) return -inner;
        if (node is not BoundLiteral { Kind: LiteralKind.Integer or LiteralKind.Decimal } literal) return null;
        try { return Trulic.Runtime.Rational.ParseExact(literal.Value); }
        catch (FormatException) { return null; }
    }

    private static bool SameExpr(BoundExpr? a, BoundExpr? b, bool aByName, bool bByName)
    {
        if (a is null || b is null) return false;
        a = HirBinder.Unwrap(a);
        b = HirBinder.Unwrap(b);

        if (IdentifierName(a, aByName) is { } leftId && IdentifierName(b, bByName) is { } rightId)
            return leftId == rightId;

        if (MemberAccessParts(a, aByName) is { } leftMember && MemberAccessParts(b, bByName) is { } rightMember)
            return leftMember.Member == rightMember.Member
                && SameExpr(leftMember.Object, rightMember.Object, aByName, bByName);

        return (a, b) switch
        {
            (BoundLiteral x, BoundLiteral y) => x.Kind == y.Kind && x.Value == y.Value,
            (BoundIndex x, BoundIndex y) =>
                SameExpr(x.Collection, y.Collection, aByName, bByName)
                && SameExpr(x.Index, y.Index, aByName, bByName),
            (BoundUnary x, BoundUnary y) =>
                x.Operator == y.Operator && SameExpr(x.Operand, y.Operand, aByName, bByName),
            (BoundBinary x, BoundBinary y) =>
                x.Operator == y.Operator
                && SameExpr(x.Left, y.Left, aByName, bByName)
                && SameExpr(x.Right, y.Right, aByName, bByName),
            (BoundCall x, BoundCall y) =>
                SameExpr(x.Callee, y.Callee, aByName, bByName)
                && SameArgs(x.Arguments, y.Arguments, aByName, bByName),
            _ => false,
        };
    }

    private static string? IdentifierName(BoundExpr expr, bool byName) => expr switch
    {
        BoundFieldReference { WrittenWithSelf: true, WrittenName: not null, Name: var name } => name,
        BoundFieldReference { WrittenWithSelf: true, Name: var field } => byName ? field : null,
        BoundReference { SelfObject: not null, Name: var field } => byName ? field : null,
        BoundReference selfPath when selfPath.WrittenPath is ["self", var field] => byName ? field : null,
        BoundReference reference => reference.Name,
        _ => null,
    };

    private static (BoundExpr Object, string Member)? MemberAccessParts(BoundExpr expr, bool byName) => expr switch
    {
        BoundMemberAccess member => (member.Object, member.Member),
        BoundReference { SelfObject: { } self, Name: var member } when !byName => (self, member),
        _ => null,
    };

    private static bool SameArgs(IReadOnlyList<BoundExpr> a, IReadOnlyList<BoundExpr> b, bool aByName, bool bByName)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!SameExpr(a[i], b[i], aByName, bByName)) return false;
        return true;
    }

    private static bool Diverges(BoundBlock block)
    {
        if (block.Result is not null || block.Statements.Length == 0)
            return false;
        return block.Statements[^1] switch
        {
            BoundReturn or BoundReject => true,
            BoundIf { Else: { } elseBlock } ifs => Diverges(ifs.Then) && Diverges(elseBlock),
            _ => false,
        };
    }

    private static IReadOnlyList<BoundExpr> DropShadowed(
        IReadOnlyList<BoundExpr> facts, IEnumerable<string> bound, bool byName)
    {
        var names = new List<string>(bound);
        if (names.Count == 0 || facts.Count == 0) return facts;
        var kept = new List<BoundExpr>(facts.Count);
        foreach (var fact in facts)
        {
            var shadowed = false;
            foreach (var name in names)
                if (ReferencesName(fact, name, byName)) { shadowed = true; break; }
            if (!shadowed) kept.Add(fact);
        }
        return kept;
    }

    private static bool ReferencesName(BoundNode node, string name, bool byName)
    {
        foreach (var current in HirWalk.DescendantsAndSelf(node))
        {
            switch (current)
            {
                case BoundFieldReference { WrittenWithSelf: true } selfField:
                    if (string.Equals("self", name, StringComparison.Ordinal)
                        || byName && string.Equals(selfField.Name, name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundReference { SelfObject: not null } selfRef:
                    if (string.Equals("self", name, StringComparison.Ordinal)
                        || byName && string.Equals(selfRef.Name, name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundReference selfPath when selfPath.WrittenPath is ["self", var field]:
                    if (string.Equals("self", name, StringComparison.Ordinal)
                        || byName && string.Equals(field, name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundReference reference:
                    if (string.Equals(reference.Name, name, StringComparison.Ordinal))
                        return true;
                    break;
                case BoundPath { Parts.Length: > 0 } path:
                    if (string.Equals(path.Parts[0], name, StringComparison.Ordinal)
                        || byName && path.Parts.Length >= 2 && path.Parts[0] == "self"
                           && string.Equals(path.Parts[1], name, StringComparison.Ordinal))
                        return true;
                    break;
            }
        }
        return false;
    }

    private sealed class ByIdentity : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByIdentity Instance = new();
        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);
        public int GetHashCode(SyntaxNode obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
