using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>The binder's typing pass: it walks each expression root of a module once and writes into the module's
/// <see cref="BoundFacts"/> each node's type, the conversion at the slot it fills, what each name resolves to, the joins
/// and the holes, and, as it finishes a root, the scope at each node. It reads the code through its own
/// <see cref="HirReader"/>, which carries what the pass has recorded so far.</summary>
internal sealed partial class HirTyping
{
    private static readonly SourceLocation NoLocation = new(0, 0);
    private static readonly Dictionary<string, string> EmptyScope = new();
    private static readonly Dictionary<string, WrittenType> EmptyTypes = new();

    private readonly ParsedModule _module;
    private readonly ModuleSyntax? _syntax;
    private readonly ModuleAnalysis _analysis;
    private BoundFacts _typed;
    private readonly Dictionary<SyntaxView, FunctionDeclarationSyntax> _bodies = new();
    private readonly Dictionary<SyntaxNode, string> _declaringModules;
    private readonly Dictionary<SyntaxView, BoundType?> _rootSlots = new();

    private readonly HashSet<SyntaxView> _pathValues = [];

    private readonly HashSet<SyntaxView> _unpinnedRowValues = [];
    private readonly Dictionary<SyntaxView, FunctionDeclarationSyntax> _rowOwners = new();
    private readonly Dictionary<SyntaxView, TransitionHead> _transitionHeads = new();
    private readonly Dictionary<SyntaxView, WrittenType> _queryPredicates = new();
    private readonly HashSet<SyntaxView> _opaqueRejections = [];
    private readonly HashSet<SyntaxView> _ownedRejectionLeaves = [];
    private readonly HashSet<SyntaxView> _functionCheckHeads = [];
    private readonly HashSet<SyntaxView> _clauseFreeCheckLeaves = [];
    private readonly HashSet<SyntaxView> _unclosedHeads = [];

    private readonly Dictionary<SyntaxView, CallExpressionSyntax> _targetCalls = new();
    private readonly HashSet<SyntaxView> _targetNames = [];

    private HashSet<string>? _moduleQualifiers;

    private readonly HashSet<SyntaxView> _rejectionTargets = [];

    private readonly HashSet<SyntaxView> _expectedRejections = [];
    private readonly Dictionary<SyntaxView, TransitionsBlockSyntax> _transitionExpectedBlocks = new();
    private readonly Dictionary<SyntaxView, FactGroupSyntax> _factExpectedGroups = new();

    private readonly Dictionary<SyntaxView, string> _conditions = new();

    private readonly Dictionary<SyntaxView, CallExpressionSyntax> _historyReceivers = new();
    private readonly Dictionary<SyntaxView, Dictionary<string, BoundType?>> _rootNames = new();

    private readonly Dictionary<SyntaxView, (FunctionDeclarationSyntax Function, ForallBlockSyntax Block)> _forallRoots = new();
    private readonly Dictionary<ForallBindingSyntax, List<(SyntaxView Site, BoundType Type)>> _bindingUses = new();
    private readonly Dictionary<ForallBindingSyntax, BoundType> _bindingTypes = new();
    private bool _bindingsPinned;

    private SyntaxView? _root;

    private (HashSet<SyntaxView> Named, HashSet<SyntaxView> Received, HashSet<SyntaxView> Nested) _reach = ([], [], []);

    private IReadOnlyDictionary<string, ScopeType>? _subjectMembers;
    private BoundType? _predicateSubjectType;

    private readonly Dictionary<SyntaxView, BoundType?> _returnSlots = new();
    private VariantDomains.InjectionScope? _injectionScope;

    private sealed record TransitionHead(
        BoundType? Owner, string Entry, Dictionary<SyntaxView, BoundType?> Slots, IReadOnlyList<string> Entries)
    {
        public CalledTransition Called { get; init; }
        public BoundType? Generic { get; init; }
        public CallExpressionSyntax? Previous { get; init; }

        public VerifyExpectationSyntax? Expected { get; init; }
    }

    /// <summary>How this pass reads its module: the reader it starts with, or, while it walks a root, one that reads
    /// the types it has recorded and the types the root's <c>let</c>s hold so far.</summary>
    private HirReader _reader;

    internal HirReader Reader => _reader;

    private static ModuleSyntax? SyntaxOf(ParsedModule module) =>
        module.SyntaxTree is { } tree ? ModuleSyntax.Of(tree) : null;

    private static IReadOnlyList<DeclarationSyntax> DeclarationsOf(ParsedModule module) =>
        SyntaxOf(module)?.Declarations ?? [];

    private static IReadOnlyList<ImportSyntax> ImportsOf(ParsedModule module) =>
        SyntaxOf(module)?.Imports ?? [];

    private HirTyping(ParsedModule module, ModuleAnalysis analysis, FunctionDeclarationSyntax? onlyFn = null)
    {
        _module = module;
        _syntax = SyntaxOf(module);
        _analysis = analysis;
        _typed = new BoundFacts(module);
        _reader = HirReader.Typing(analysis);
        if (onlyFn is not null)
        {
            if (onlyFn.Body is not null)
                _bodies[onlyFn.Body] = onlyFn;
            _declaringModules = analysis.SharedDeclaringModules();
            CollectFunctionRootSlots(onlyFn);
            CollectFunctionOpenForallBindings(onlyFn);
            return;
        }
        foreach (var function in DeclarationsOf(module).OfType<FunctionDeclarationSyntax>())
            if (function.Body is not null)
                _bodies[function.Body] = function;
        _declaringModules = analysis.SharedDeclaringModules();
        CollectRootSlots();
        CollectOpenForallBindings();
    }

    private void CollectOpenForallBindings()
    {
        foreach (var function in DeclarationsOf(_module).OfType<FunctionDeclarationSyntax>())
            CollectFunctionOpenForallBindings(function);
    }

    private void CollectFunctionOpenForallBindings(FunctionDeclarationSyntax function)
    {
        foreach (var block in function.ForallBlocks)
        {
            if (!block.Bindings.Any(binding => OpenBinding(function, binding))) continue;
            if (block.Where is not null) _forallRoots[block.Where] = (function, block);
            foreach (var assertion in block.Assertions)
            {
                foreach (var input in assertion.Inputs) _forallRoots[input] = (function, block);
                if (assertion.Expected is not { } expected) continue;
                if (expected.EqualityValue is not null) _forallRoots[expected.EqualityValue] = (function, block);
                if (expected.Law is not null) _forallRoots[expected.Law] = (function, block);
                if (expected.RejectsValue is not null) _forallRoots[expected.RejectsValue] = (function, block);
                foreach (var emitted in expected.EmitsValues ?? []) _forallRoots[emitted] = (function, block);
                foreach (var item in (expected.PatternItems ?? []).Concat(expected.PayloadExpectations.SelectMany(p => p.ExpectationItems)))
                {
                    if (item.Value is not null) _forallRoots[item] = (function, block);
                    else if (item.Predicate is not null) _forallRoots[item.Predicate] = (function, block);
                }
            }
        }
    }

    private bool UntypedBindingUse(SyntaxView node) =>
        node is NameExpressionSyntax { Name: { } idName } id && _typed.SymbolOf(id) is Symbol.Parameter
        && _root is not null && _forallRoots.TryGetValue(_root, out var forall)
        && forall.Block.Bindings.Any(binding => string.Equals(binding.Name, idName, StringComparison.Ordinal)
            && OpenBinding(forall.Function, binding) && !_bindingTypes.ContainsKey(binding));

    internal static bool OpenBinding(FunctionDeclarationSyntax function, ForallBindingSyntax binding) =>
        binding.Type is null
        && binding.Name is { } name
        && !function.Params.Any(parameter => string.Equals(parameter.Name, name, StringComparison.Ordinal));

    private bool PinForallBindings()
    {
        _bindingsPinned = true;
        foreach (var pair in _bindingUses)
        {
            var binding = pair.Key;
            var uses = pair.Value;
            var distinct = new List<(SyntaxView Site, BoundType Type)>();
            foreach (var use in uses)
                if (!distinct.Any(seen => ModuleAnalysis.SameType(seen.Type, use.Type)))
                    distinct.Add(use);
            if (distinct.Count == 1)
            {
                _bindingTypes[binding] = distinct[0].Type;
                continue;
            }
            _typed.RecordUsedAtTwoTypes(binding);
            if (SiblingJoin(uses.Select(use => (use.Site, use.Type)).ToList(), _analysis) is { } refusal)
            {
                _typed.ReportHole(new Diagnostic(DiagnosticCodes.DistinctAliasMixing,
                    SiblingJoinMessage(refusal.Pair), DiagnosticSeverity.Error, refusal.Other.Location), binding, [binding]);
                continue;
            }
            _typed.ReportHole(TypeNotInferred(binding,
                $"`{binding.Name}` is used as " + string.Join(" and as ", distinct.Take(2).Select(use =>
                    $"`{use.Type.Name.Format()}` at {use.Site.Location.Line}:{use.Site.Location.Column}"))
                + $", which are not one type. State it: `forall ({binding.Name}: …)`"), binding, [binding]);
        }
        if (_bindingTypes.Count == 0) return false;
        foreach (var pair in _forallRoots)
            foreach (var binding in pair.Value.Block.Bindings)
                if (binding.Name is { } bindingName && _bindingTypes.TryGetValue(binding, out var type))
                {
                    if (!_rootNames.TryGetValue(pair.Key, out var names))
                        _rootNames[pair.Key] = names = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
                    names[bindingName] = type;
                }
        return true;
    }

    private void CollectFunctionRootSlots(FunctionDeclarationSyntax function)
    {
        // A row checks the value a call answers: the success value of an extern that answers `Result<T, E>`.
        var result = _analysis.BindType(ExternContracts.GetSuccessType(function));
        var rejects = function.Rejects is null ? null : _analysis.BindType(function.Rejects);
        foreach (var block in function.VerifyBlocks)
            FunctionRows(block.Assertions, function, result, rejects);
        foreach (var block in function.ForallBlocks)
        {
            FunctionRows(block.Assertions, function, result, rejects);
            if (block.Where is not null) Slot(block.Where, Boolean(block.Where));
        }
        var checkChannel = ExternContracts.GetEffectiveRejects(function);
        Checks(function.Checks, rejects ?? (checkChannel is null ? null : _analysis.BindType(checkChannel)), function);
    }

    private void CollectRootSlots()
    {
        foreach (var declaration in DeclarationsOf(_module))
        {
            switch (declaration)
            {
                case FunctionDeclarationSyntax function:
                    CollectFunctionRootSlots(function);
                    break;
                case TypeAliasDeclarationSyntax alias:
                {
                    var baseType = alias.BaseType is null ? null : _analysis.BindType(alias.BaseType);
                    BoundType? rejects = null;
                    Checks(alias.Checks, rejects, aliasMessages: true);
                    foreach (var block in alias.VerifyBlocks)
                        foreach (var assertion in block.Assertions)
                        {
                            foreach (var slot in Row(assertion, AliasRowSlots(assertion, alias)))
                            {
                                RowSlot(slot.Input, slot.Type);
                                Source(slot.Input, $"input of type alias '{alias.Name}'");
                            }
                            if (assertion.Expected is { } expected)
                                Expectation(expected, baseType, rejects,
                                    expectedSource: $"expected value of type alias '{alias.Name}'", comparedByEquality: true);
                        }
                    break;
                }
                case ShapeDeclarationSyntax { Name: { } shapeName } shape:
                    Aggregate(shape, shapeName, shape.Checks, shape.Examples, shape.Transitions, shape.TypeParams);
                    break;
                case EntityDeclarationSyntax { Name: { } entityName } entity:
                    Aggregate(entity, entityName, entity.Checks, entity.Examples, entity.Transitions, entity.TypeParams);
                    break;
                case UnionDeclarationSyntax { Name: { } unionName, Transitions: { } unionTransitions } union:
                    // A union's own block (#744): the state is the union value.
                    Aggregate(union, unionName, [], [], unionTransitions, union.TypeParams);
                    break;
                case ConstDeclarationSyntax { Value: { } value, Type: { } constType } constant:
                    Slot(value, _analysis.BindType(constType));
                    Source(value, $"constant '{constant.Name}'");
                    break;
            }
        }
    }

    private void FunctionRows(
        IReadOnlyList<VerifyRowSyntax> assertions, FunctionDeclarationSyntax function, BoundType? result, BoundType? rejects)
    {
        foreach (var assertion in assertions)
        {
            foreach (var input in assertion.Inputs)
                _rowOwners[input] = function;
            foreach (var slot in Row(assertion, FunctionRowSlots(assertion, function)))
            {
                RowSlot(slot.Input, slot.Type);
                Source(slot.Input, slot.SourceIn($"function '{function.Name}'"));
            }
            if (assertion.Expected is { } expected)
                Expectation(expected, result, rejects, function, comparedByEquality: true);
        }
    }

    private void Expectation(
        VerifyExpectationSyntax expected, BoundType? result, BoundType? rejects, FunctionDeclarationSyntax? owner = null,
        bool transitionRow = false, string? expectedSource = null, bool comparedByEquality = false, bool channelWhenTyped = false)
    {
        void Own(SyntaxView node)
        {
            if (owner is not null) _rowOwners[node] = owner;
        }
        if (expectedSource is not null)
            foreach (var item in expected.PatternItems ?? [])
                if (item.Value is { } itemValue && item.Path is [var name])
                    Source(itemValue, $"field '{name}' of {expectedSource}");
        if (expected.EqualityValue is not null)
        {
            RowSlot(expected.EqualityValue, result);
            Source(expected.EqualityValue, expectedSource);
            _rowComparisons.Add(expected.EqualityValue);
            if (comparedByEquality && expected.ComparisonOp is "==" or "!=")
            {
                _equalityComparisons.Add(expected.EqualityValue);
                for (var operand = expected.EqualityValue; operand is SomeExpressionSyntax { Value: { } someVal }; operand = someVal)
                    _rowComparisons.Add(someVal);
            }
            Own(expected.EqualityValue);
        }
        if (expected.Law is not null)
        {
            Slot(expected.Law, Boolean(expected.Law));
            Own(expected.Law);
        }
        if (expected.RejectsValue is not null)
        {
            if (transitionRow && TransitionRejections.NamesNotAllowed(expected.RejectsValue))
                Rejection(expected.RejectsValue, null);
            else
            {
                Target(expected.RejectsValue);
                if (rejects is not null || !(transitionRow || channelWhenTyped)) Rejection(expected.RejectsValue, rejects);
            }
            _expectedRejections.Add(expected.RejectsValue);
            Own(expected.RejectsValue);
        }
        if (expected.EmitsValues is not null)
            foreach (var emitted in expected.EmitsValues) Own(emitted);
        foreach (var payload in expected.PayloadExpectations)
            Items(payload.ExpectationItems, payload.Type is { } caseType ? _analysis.PayloadCaseType(caseType) : null);
        if (expected.PatternItems is not null)
            Items(expected.PatternItems, result);

        void Items(IReadOnlyList<FieldExpectationSyntax> items, BoundType? subject)
        {
            foreach (var item in items)
            {
                _typed.RecordFieldOwner(item.Node, subject);
                if (item.Value is not null)
                {
                    Own(item);
                }
                else if (item.Predicate is { } predicate)
                {
                    Condition(predicate, "a predicate in `is { … }`");
                    Own(predicate);
                }
            }
        }
    }

    private void Checks(IReadOnlyList<CheckClauseSyntax> checks, BoundType? rejects, FunctionDeclarationSyntax? function = null,
        bool aliasMessages = false)
    {
        var channel = function is null ? null : ExternContracts.GetEffectiveRejects(function);
        var channelHasNoTypeSlot = channel is not null && rejects is null;
        foreach (var check in checks)
        {
            if (check.Condition is { } condition)
                Condition(condition, "a `check` condition");
            if (check.RejectsExpr is not { } rejectsExpr)
                continue;
            if (aliasMessages && RejectionForms.Resolve(rejectsExpr) is null)
            {
                Slot(rejectsExpr, _analysis.BuiltInType("String", rejectsExpr.Location));
                continue;
            }
            if (function is not null) _functionCheckHeads.Add(rejectsExpr);
            if (function is not null && RejectionHeads.RefusesParameterCheckHead(rejectsExpr, function))
            {
                if (channel is not null)
                    Rejection(rejectsExpr, null);
                continue;
            }
            if (function is not null && channel is null)
            {
                foreach (var leaf in ResultFlow.Leaves(rejectsExpr))
                {
                    _functionCheckHeads.Add(leaf);
                    _clauseFreeCheckLeaves.Add(leaf);
                    if (RejectionForms.Resolve(leaf) is null
                        || leaf is CallExpressionSyntax { Target: { } leafTarget } call && (_analysis.CallCallee(leafTarget) is not null
                            || _analysis.AliasCall(leafTarget) is not null || IsReceiverCall(call, function)))
                        continue;
                    var unclosed = UnclosedCase(leaf);
                    if (unclosed is not null) _unclosedHeads.Add(leaf);
                    Rejection(leaf, unclosed);
                }
                continue;
            }
            if (function is not null && channel is not null && ResultFlow.Branches(rejectsExpr))
            {
                BranchingRejection(rejectsExpr, function);
                continue;
            }
            if (function is not null && rejectsExpr is CallExpressionSyntax { Target: { } calledTarget } called
                && (_analysis.CallCallee(calledTarget) is not null
                    || IsReceiverCall(called, function, channelHasNoTypeSlot)))
            {
                continue;
            }
            if (function is not null && OwnedRejection(rejectsExpr, function))
                continue;
            if (function is not null && BareMember(rejectsExpr) is { } member)
                Rejection(rejectsExpr, ChannelOf(function, rejectsExpr, member));
            else if (!channelHasNoTypeSlot || RejectionForms.ResolveNamed(rejectsExpr) is not null)
                Rejection(rejectsExpr, rejects);
        }
    }

    private bool IsReceiverCall(CallExpressionSyntax call, FunctionDeclarationSyntax function, bool channelHasNoTypeSlot = false) =>
        call.Target is QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path
            && function.Params.Any(parameter => parameter.Name == path.Parts[0])
            && (channelHasNoTypeSlot || _analysis.TakesAReceiver(path.Parts[^1]))
        || call.Target is MemberAccessExpressionSyntax { Object: NameExpressionSyntax { Name: { } receiverName }, MemberName: { } memberName }
            && function.Params.Any(parameter => parameter.Name == receiverName)
            && (channelHasNoTypeSlot || _analysis.TakesAReceiver(memberName));

    private void BranchingRejection(SyntaxView head, FunctionDeclarationSyntax function)
    {
        foreach (var leaf in ResultFlow.Leaves(head))
            if (!OwnedRejection(leaf, function) && BareMember(leaf) is { } member && ChannelOf(function, leaf, member) is { } slot)
                Rejection(leaf, slot);
    }

    /// <summary>Whether <paramref name="form"/> names a rejection that a check of an alias or a record owns, on a
    /// channel of <paramref name="function"/>.</summary>
    private bool OwnedRejection(SyntaxView form, FunctionDeclarationSyntax function)
    {
        if (form is CallExpressionSyntax { Target: { } target } && _analysis.CallCallee(target) is not null
            || RejectionHeads.OwnedRejectionAt(
                form, new RejectionHeadSite(Channels: RejectionChannels.Of(function, _analysis.RejectionDomains)),
                _analysis.RejectionScope) is not { Group: var owner })
            return false;
        Rejection(form, null);
        _ownedRejectionLeaves.Add(form);
        if (_analysis.BindTypeNamedIn(owner.Name, owner.DeclaringModule ?? _module.Name) is { } type)
            _rejectionOwners[form] = type;
        return true;
    }

    /// <summary>The declaration whose check owns the rejection that a head names.</summary>
    private readonly Dictionary<SyntaxView, BoundType> _rejectionOwners = [];

    private void Rejection(SyntaxView form, BoundType? channel)
    {
        Target(form);
        if (channel is not null) Slot(form, channel);
        else _opaqueRejections.Add(form);
    }

    private RejectionForm? BareMember(SyntaxView form) =>
        TypeChecker.BareVariantSpelling(form) is not null
        && RejectionForms.Resolve(form) is { Owner: null } member
        && !NamesAliasRejection(form)
            ? member
            : null;

    private BoundType? ChannelOf(FunctionDeclarationSyntax function, SyntaxView form, RejectionForm rejection)
    {
        if (form is CallExpressionSyntax && _analysis.BareFunctionNames.Contains(rejection.Variant))
            return null;
        // The carrying channel's own type, bound where it is declared.
        var index = _analysis.RejectionDomains;
        return RejectionHeads.Judge(rejection, RejectionChannels.Of(function, index), _analysis.RejectionScope)
            is { Verdict: HeadVerdict.Resolved, Kind.Group: { IsAliasRejection: false } group }
            ? _analysis.BindTypeNamedIn(group.Name, group.DeclaringModule)
            : null;
    }

    private BoundType? UnclosedCase(SyntaxView form) =>
        RejectionHeads.UnclosedHead(form, _analysis.BareFunctionNames) is { } unclosed
        && RejectionHeads.JudgeUnclosed(unclosed, _analysis.RejectionScope)
            is { Verdict: HeadVerdict.Resolved, Kind.Group: { IsAliasRejection: false } group }
            ? _analysis.BindTypeNamedIn(group.Name, group.DeclaringModule)
            : null;

    private BoundType? RejectSlot(SyntaxView error)
    {
        if (_root is null
            || !_bodies.TryGetValue(_root, out var function)
            || ExternContracts.GetEffectiveRejects(function) is null
            || OwnedRejection(error, function)
            || error is CallExpressionSyntax { Target: { } calledTarget } && _analysis.CallCallee(calledTarget) is not null
            || BareMember(error) is not { } member)
            return null;
        if (ChannelOf(function, error, member) is { } slot)
            return slot;
        Rejection(error, null);
        return null;
    }

    private bool NamesAliasRejection(SyntaxView form) =>
        RejectionForms.Resolve(form) is { } written
        && RejectionHeads.NamesAliasRejection(written, _analysis.RejectionDomains);

    private void Target(SyntaxView form)
    {
        _rejectionTargets.Add(form);
        _typed.RecordRejectionHead(form.Location);
        switch (form)
        {
            case CallExpressionSyntax { Target: { } target }:
                _rejectionTargets.Add(target);
                _typed.RecordRejectionHead(target.Location);
                break;
            case ConstructExpressionSyntax { Type: { } type }:
                _rejectionTargets.Add(type);
                break;
        }
    }

    private void Aggregate(
        DeclarationSyntax declaration, string name, IReadOnlyList<CheckClauseSyntax> checks,
        IReadOnlyList<ExampleBlockSyntax> examples, TransitionsBlockSyntax? transitions,
        IReadOnlyList<string>? typeParams = null)
    {
        var named = _analysis.BindTypeNamed(name);
        // Inside its own declaration, a generic host is the instance at its own parameters. A row names another instance.
        var owner = named is { TypeArguments.Count: 0 } && typeParams is { Count: > 0 }
            ? named with
            {
                TypeArguments = [.. typeParams.Select(parameter => BoundType.Made(
                    parameter, new BoundTypeIdentity.TypeParameter(_module.Name, name, parameter), [], new SourceLocation(0, 0)))],
            }
            : named;
        Checks(checks, null, aliasMessages: true);
        foreach (var example in examples)
        {
            var exampleType = example.Type is null ? named : _analysis.BindType(example.Type) ?? named;
            foreach (var assignment in example.Assignments)
            {
                _typed.RecordFieldOwner(assignment, exampleType);
                if (assignment.Path.Count > 0 && assignment.Value is { } value && exampleType is not null)
                    BuildSlot(value, exampleType, assignment.Path);
            }
        }
        foreach (var check in checks)
            if (check.Condition is { } condition)
                Self(condition, owner);
        if (transitions is null) return;
        var decoration = _analysis.TransitionFold.Of(declaration);
        if (decoration is { Refused: true }) return;
        var state = transitions.TargetField is not { } targetField
            ? owner
            : owner is null ? null : _analysis.MemberTypeOf(owner, targetField);
        if (decoration is not null)
        {
            var seenDecorations = new HashSet<TransitionSyntax>();
            foreach (var lent in decoration.Transitions)
            {
                if (lent.Decoration is not { Clauses: { } clauses } || !seenDecorations.Add(lent.Decoration))
                    continue;
                foreach (var check in clauses.Checks)
                {
                    if (check.Condition is { } cond)
                    {
                        Condition(cond, "a `check` condition");
                        Self(cond, owner);
                    }
                    if (check.RejectsExpr is { } rej)
                    {
                        Self(rej, owner);
                        Target(rej);
                    }
                }
                foreach (var value in clauses.Events) Self(value, owner);
                foreach (var update in clauses.WithUpdates)
                {
                    _typed.RecordFieldOwner(update, owner);
                    if (update.Value is not { } val) continue;
                    Self(val, owner);
                    if (update.Path.Count > 0 && owner is not null)
                        FieldSlot(val, owner, update.Path);
                }
            }
        }
        else
        {
            foreach (var entry in transitions.Entries)
            {
                if (entry.OtherwiseRejects is { } otherwise)
                {
                    Self(otherwise, owner);
                    Target(otherwise);
                }
                foreach (var arrow in entry.Arrows)
                {
                    ArrowPatterns(null, arrow, state, null);
                    BinderCollisions(entry, null, arrow, transitions.Capabilities);
                    // A guard (#744) is a Boolean over the parameters and the state.
                    if (arrow.Guard is { } guard)
                    {
                        Condition(guard, "a `when` guard");
                        Self(guard, owner);
                    }
                    if (arrow.TargetVariant is { } target)
                    {
                        Slot(target, state);
                        TargetName(target);
                        Self(target, owner);
                    }
                    foreach (var check in arrow.Checks)
                    {
                        if (check.Condition is { } cond)
                        {
                            Condition(cond, "a `check` condition");
                            Self(cond, owner);
                        }
                        if (check.RejectsExpr is { } rej)
                        {
                            Self(rej, owner);
                            Target(rej);
                        }
                    }
                    foreach (var value in arrow.Events) Self(value, owner);
                    foreach (var update in arrow.WithUpdates)
                    {
                        _typed.RecordFieldOwner(update, owner);
                        if (update.Value is not { } val) continue;
                        Self(val, owner);
                        if (update.Path.Count > 0 && owner is not null)
                            FieldSlot(val, owner, update.Path);
                    }
                }
            }
        }
        if (transitions.InitRecord is { } record && owner is not null)
            foreach (var assignment in record)
            {
                _typed.RecordFieldOwner(assignment, owner);
                if (assignment.Path.Count > 0 && assignment.Value is { } val)
                    BuildSlot(val, owner, assignment.Path);
            }
        foreach (var group in transitions.Handles)
        {
            var events = group.Union is null ? null : _analysis.BindType(group.Union);
            foreach (var fact in group.Facts)
            {
                var factName = fact.Name ?? "";
                // The binding is the whole case, as a `match` arm's is (D2 A).
                var held = events is null ? null
                    : factName.Length == 0 ? events
                    : _analysis.CaseTypeOf(events, factName, InjectionScope) ?? events;
                var wholeName = RetiredFactBindings.BindingOf(fact, _analysis);
                void Root(SyntaxView root)
                {
                    Self(root, owner);
                    if (wholeName is { } named && fact.HeadPattern is { } headBinder)
                        AddRootBinder(root, named, (RetiredFactBindings.WholeBinderOf(headBinder, _analysis) ?? headBinder).Node);
                    if (wholeName is { } binding && held is not null)
                        _rootNames[root][binding] = held;
                }
                ReservedHeadBinders(fact);
                foreach (var arrow in fact.Arrows)
                {
                    ArrowPatterns(fact, arrow, state, events);
                    BinderCollisions(null, fact, arrow, []);
                    if (arrow.Guard is { } guard)
                    {
                        Condition(guard, "a `when` guard");
                        Root(guard);
                    }
                    if (arrow.TargetVariant is { } target)
                    {
                        Slot(target, state);
                        TargetName(target);
                        Root(target);
                    }
                    foreach (var check in arrow.Checks)
                    {
                        if (check.Condition is { } cond)
                        {
                            Condition(cond, "a `check` condition");
                            Root(cond);
                        }
                        if (check.RejectsExpr is { } rej)
                        {
                            Root(rej);
                            Target(rej);
                        }
                    }
                    foreach (var value in arrow.Events) Root(value);
                    foreach (var update in arrow.WithUpdates)
                    {
                        _typed.RecordFieldOwner(update, owner);
                        if (update.Value is not { } val) continue;
                        Root(val);
                        if (update.Path.Count > 0 && owner is not null)
                            FieldSlot(val, owner, update.Path);
                    }
                }
            }
        }
        var rows = transitions.VerifyBlocks.SelectMany(block => block.Assertions.Select(row => (row, (ForallBlockSyntax?)null)))
            .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions.Select(row => (row, (ForallBlockSyntax?)block))));
        CallExpressionSyntax? previous = null;
        foreach (var (assertion, claim) in rows)
        {
            if (!assertion.ContinuesHistory) previous = null;
            if (assertion.Given is { } given)
                foreach (var instance in given.Concat(assertion.Results ?? [])) Self(instance, named);
            if (assertion.ContinuesHistory && assertion.Inputs.Count > 0)
                _rootNames[assertion.Inputs[0]] = new(StringComparer.Ordinal) { [NameExpressionSyntax.HistoryName] = named };
            if (assertion.Query is { } query)
            {
                if (previous is not null && assertion.Inputs.Count > 0)
                    _historyReceivers[assertion.Inputs[0]] = previous;
                if (_analysis.FunctionsByName.TryGetValue(query, out var function))
                {
                    FunctionRows([assertion], function, _analysis.BindType(ExternContracts.GetSuccessType(function)),
                        function.Rejects is null ? null : _analysis.BindType(function.Rejects));
                    if (function.ReturnType is { } result)
                        foreach (var item in assertion.Expected?.PatternItems ?? [])
                            if (item.Predicate is { } predicate)
                                _queryPredicates[predicate] = WrittenType.Of(result);
                }
                continue;
            }
            if (assertion.TransitionHead() is { Target: NameExpressionSyntax { Name: { } targetName } } head)
            {
                var generic = transitions.TargetField is null && state is { TypeArguments.Count: > 0 }
                    && state.TypeArguments.All(a => a.Identity is BoundTypeIdentity.TypeParameter)
                    ? state
                    : null;
                var called = CalledBy(head, name, transitions, decoration, claim,
                    previous is null ? null : _transitionHeads[previous].Called.Instance);
                var rowSlots = Row(assertion, TransitionRowSlots(head, name, transitions, decoration, called.Index));
                foreach (var slot in rowSlots)
                    Source(slot.Input, slot.SourceIn($"transition '{targetName}'"));
                var slots = new Dictionary<SyntaxView, BoundType?>();
                foreach (var slot in rowSlots)
                    slots[slot.Input] = generic is null ? slot.Type
                        : slot.Kind == RowSlotKind.Receiver ? generic
                        : generic.TypeArguments.FirstOrDefault(a => a.Name.Head == slot.Declared!.Head && slot.Declared.Arguments.Count == 0)
                          ?? slot.Type;
                ImmutableArray<string> transitionNames = decoration is not null
                    ? [.. decoration.Transitions.Select(lent => lent.Declared.Name).OfType<string>()]
                    : [.. transitions.Entries.Select(entry => entry.Name).OfType<string>()];
                _transitionHeads[head] = new TransitionHead(
                    named, targetName, slots, transitionNames)
                {
                    Called = called,
                    Generic = generic,
                    Previous = previous,
                    Expected = assertion.Expected,
                };
                previous = head;
            }
            else if (TransitionFacts.SequenceOf(assertion) is { } sequence)
            {
                var group = TransitionFacts.GroupOf(transitions, sequence, _analysis, TransitionFacts.UnionsIn(_analysis));
                var events = group?.Union is null ? null : _analysis.BindType(group.Union);
                if (group is { Union: { } groupUnion })
                    Slot(sequence, _analysis.BindType("List", [groupUnion], sequence.Location));
                foreach (var element in sequence.Elements)
                    Slot(element, events);
                if (TransitionFacts.FromStateOf(assertion) is { } from && !transitions.WholeRecord)
                {
                    Slot(from, state);
                    Source(from, TransitionFacts.FromStatePosition(name));
                }
                var rejects = group is not null && TransitionRejections.FactPayloads(group).Any();
                if (rejects && assertion.Expected?.RejectsValue is { } rejected)
                    _factExpectedGroups[rejected] = group!;
                if (assertion.Expected is { } seqExpected)
                    Expectation(seqExpected, state is not null && transitions.TargetField is null ? state : named,
                        null, channelWhenTyped: rejects, expectedSource: TransitionFacts.ExpectedValuePosition(name));
                continue;
            }
            if (assertion.Expected is { } rowExpected)
            {
                if (rowExpected.RejectsValue is { } form)
                    _transitionExpectedBlocks[form] = transitions;
                Expectation(rowExpected, named, null, transitionRow: true,
                    expectedSource: TransitionFacts.ExpectedValuePosition(name));
            }
        }
        foreach (var block in transitions.ForallBlocks)
        {
            if (block.Where is not null) Slot(block.Where, Boolean(block.Where));
            if (block.Assertions.Any(row => row.TransitionHead() is { } head && _transitionHeads.TryGetValue(head, out var call) && call.Called.ByType))
                _claimScopes[block] = TransitionClaims.Scope(
                    block, transitions, WrittenType.Simple(name, declaration.Location), decoration, IndexCalledBy);
        }
    }

    private static bool IsBareStateName(SyntaxView pattern) =>
        pattern is NameExpressionSyntax or NamePatternSyntax or CasePatternSyntax { Parts.Count: 1, HeadTypeArguments.Count: 0 };

    private void ArrowPatterns(FactSyntax? fact, TransitionArrowSyntax arrow, BoundType? state, BoundType? events)
    {
        var roots = ExpressionRootEnumerator.ArrowNodes(arrow).ToList();
        var patterns = new List<(SyntaxView Pattern, BoundType? Subject, bool Seeds)>();
        // A fact's head is typed once, with its first arrow.
        // A retired head `Case(x)` binds the whole value, as `Case x` does, and seeds no root.
        if (fact?.HeadPattern is { } head && !IsBareStateName(head) && arrow.Equals(fact.Arrows[0]))
            patterns.Add((head, events, head is not BoundCasePatternSyntax && RetiredFactBindings.WholeBinderOf(head, _analysis) is null));
        else if (fact?.HeadPattern is { } bound && TransitionPatterns.Binds(bound))
            patterns.Add((bound, events, bound is not BoundCasePatternSyntax && RetiredFactBindings.WholeBinderOf(bound, _analysis) is null));
        var sources = arrow.Sources.Any(p => !IsBareStateName(p)) ? arrow.Sources : null;
        if (sources is not null)
            foreach (var source in sources)
                if (!IsBareStateName(source))
                    patterns.Add((source, state, true));
        foreach (var (pattern, subject, seeds) in patterns)
            _transitionPatterns.Add(new TransitionPattern(pattern, subject, seeds ? roots : []));
        if (sources is { Count: > 1 } list)
            _sourceLists.Add(list);
    }

    private void BinderCollisions(
        TransitionSyntax? entry, FactSyntax? fact, TransitionArrowSyntax arrow, IReadOnlyList<string> capabilities)
    {
        var sources = arrow.Sources.Any(p => !IsBareStateName(p)) ? arrow.Sources : null;
        if (sources is null)
            return;
        var reserved = Reserved(fact is not null, capabilities);
        foreach (var source in sources)
            ReservedBinders(source, "source", reserved);
        var bound = new List<(string Name, string By)>();
        if (entry is not null)
            foreach (var parameter in entry.Params)
                if (parameter.Name is { } paramName)
                    bound.Add((paramName, $"the parameter `{paramName}` of `{entry.Name}`"));
        if (fact?.HeadPattern is { } head && TransitionPatterns.Binds(head))
        {
            var retired = RetiredFactBindings.WholeBinderOf(head, _analysis);
            var retiredName = RetiredFactBindings.BinderName(retired);
            var headTarget = head switch
            {
                CasePayloadPatternSyntax payload => payload.Target,
                CallExpressionSyntax call => call.Target,
                _ => null,
            };
            var spelled = retiredName is not null && headTarget is not null
                ? $"{SyntaxSpelling.Spell(headTarget)} {retiredName}"
                : SyntaxSpelling.Spell(head);
            if (RetiredFactBindings.BindingOf(fact, _analysis) is { } whole)
                bound.Add((whole, $"the head `{spelled}`"));
            else
                foreach (var binder in TransitionPatterns.Binders(head))
                    bound.Add((binder.Value, $"the head `{spelled}`"));
        }
        if (bound.Count == 0)
            return;
        foreach (var source in sources)
            foreach (var binder in TransitionPatterns.Binders(source))
                if (bound.FirstOrDefault(b => string.Equals(b.Name, binder.Value, StringComparison.Ordinal)) is { By: { } by })
                    _binderCollisions.Add((binder.Parent!, new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"`{binder.Value}` is bound twice on this arrow: by {by} and by the source "
                            + $"`{SyntaxSpelling.Spell(source)}`; the guard, the target, the checks and the "
                            + "`with` values read each name as one value",
                        DiagnosticSeverity.Error,
                        binder.Location)
                    {
                        Help = $"rename the source's binding, so each name the arrow reads names one value",
                    }));
    }

    private static List<(string Name, string What)> Reserved(bool fact, IReadOnlyList<string> capabilities)
    {
        var reserved = new List<(string Name, string What)> { ("self", "the host a transition takes") };
        if (fact)
            reserved.Add(("event", "the fact `Apply` takes"));
        foreach (var capability in capabilities)
        {
            var what = $"the capability `{capability}` the transition takes";
            reserved.Add((capability, what));
            reserved.Add((CSharpSpelling.ToCamelCase(capability), what));
        }
        return reserved;
    }

    private void ReservedHeadBinders(FactSyntax fact)
    {
        if (fact.HeadPattern is { } head && TransitionPatterns.Binds(head))
            ReservedBinders(head, "head", Reserved(fact: true, []));
    }

    private void ReservedBinders(SyntaxView pattern, string role, List<(string Name, string What)> reserved)
    {
        foreach (var binder in TransitionPatterns.Binders(pattern))
            if (reserved.FirstOrDefault(r => string.Equals(r.Name, binder.Value, StringComparison.Ordinal)) is { What: { } what })
                _binderCollisions.Add((binder.Parent!, new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"`{binder.Value}` names {what}, so the {role} `{SyntaxSpelling.Spell(pattern)}` cannot bind it",
                    DiagnosticSeverity.Error,
                    binder.Location)
                {
                    Help = $"rename the {role}'s binding",
                }));
    }

    private readonly List<(SyntaxNode Binder, Diagnostic Diagnostic)> _binderCollisions = [];

    private sealed record TransitionPattern(SyntaxView Pattern, BoundType? Subject, IReadOnlyList<SyntaxView> Roots);

    private readonly List<TransitionPattern> _transitionPatterns = [];
    private readonly List<IReadOnlyList<SyntaxView>> _sourceLists = [];

    private void TypeTransitionPatterns()
    {
        if (_transitionPatterns.Count == 0)
            return;
        var walker = new Walker(this, new SiteIndex(null, _analysis), null, null, null,
            new Dictionary<LetStatementSyntax, BoundType>());
        foreach (var (pattern, subject, roots) in _transitionPatterns)
        {
            walker.TransitionPattern(pattern, subject);
            foreach (var binder in TransitionPatterns.Binders(pattern))
                foreach (var root in roots)
                {
                    if (!_rootNames.TryGetValue(root, out var names))
                        _rootNames[root] = names = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
                    if (_seededBinders.Add((root, binder.Value)))
                        names[binder.Value] = _typed.TypeOf(binder.Parent!);
                    // Each pattern of a source list binds the name, and the arrow reads one value whichever state it leaves.
                    AddRootBinder(root, binder.Value, binder.Parent!);
                }
        }
        foreach (var (node, message, code, branchJoin, at) in walker.Causes())
            _typed.ReportHole(new Diagnostic(code, message, DiagnosticSeverity.Error, at ?? node.Location), node, [node],
                branchJoin: branchJoin ? node : null);
        foreach (var (node, cascade) in walker.Holes())
            _typed.RecordHole(node, new BoundFacts.Hole(cascade, [node.Node]));
        foreach (var list in _sourceLists)
            SourceListBindings(list);
        foreach (var (binder, diagnostic) in _binderCollisions)
            _typed.ReportHole(diagnostic, binder, [binder]);
    }

    private readonly HashSet<(SyntaxView, string)> _seededBinders = new(RootNameComparer.Instance);

    /// <summary>The pattern nodes that bind a name an arrow's root reads as a parameter: a fact head's binder, or each
    /// source's binder of a source list.</summary>
    private readonly Dictionary<(SyntaxView, string), List<SyntaxNode>> _rootBinders = new(RootNameComparer.Instance);

    private void AddRootBinder(SyntaxView root, string name, SyntaxNode binder)
    {
        if (!_rootBinders.TryGetValue((root, name), out var binders))
            _rootBinders[(root, name)] = binders = [];
        if (!binders.Any(known => ReferenceEquals(known, binder)))
            binders.Add(binder);
    }

    private sealed class RootNameComparer : IEqualityComparer<(SyntaxView Root, string Name)>
    {
        public static readonly RootNameComparer Instance = new();
        public bool Equals((SyntaxView Root, string Name) x, (SyntaxView Root, string Name) y) =>
            x.Root.Equals(y.Root) && string.Equals(x.Name, y.Name, StringComparison.Ordinal);
        public int GetHashCode((SyntaxView Root, string Name) obj) =>
            obj.Root.GetHashCode() ^ StringComparer.Ordinal.GetHashCode(obj.Name);
    }

    private void SourceListBindings(IReadOnlyList<SyntaxView> sources)
    {
        static string Spelled(SyntaxView pattern) => SyntaxSpelling.Spell(pattern);
        string Names(SyntaxView pattern) => TransitionPatterns.Binders(pattern) is { Count: > 0 } binders
            ? string.Join(", ", binders.Select(binder => $"`{binder.Value}`"))
            : "nothing";
        var first = sources[0];
        var firstBinders = TransitionPatterns.Binders(first);
        foreach (var other in sources.Skip(1))
        {
            var binders = TransitionPatterns.Binders(other);
            var sameNames = binders.Select(b => b.Value).OrderBy(n => n, StringComparer.Ordinal)
                .SequenceEqual(firstBinders.Select(b => b.Value).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
            string? message = null;
            if (!sameNames)
                message = $"the sources of this arrow bind different names: `{Spelled(first)}` binds {Names(first)}, "
                    + $"`{Spelled(other)}` binds {Names(other)}; each pattern of a source list binds the same names, "
                    + "which the guard, the target and the checks read whichever state the arrow leaves";
            else
                foreach (var binder in binders)
                {
                    var mine = _typed.TypeOf(binder.Parent!);
                    var theirs = _typed.TypeOf(firstBinders.First(b => b.Value == binder.Value).Parent!);
                    if (mine is null || theirs is null || ModuleAnalysis.SameType(mine, theirs))
                        continue;
                    message = $"the sources of this arrow bind `{binder.Value}` at two types: `{binder.Value}` is "
                        + $"`{theirs.Name.Format()}` in `{Spelled(first)}` and `{mine.Name.Format()}` in `{Spelled(other)}`; "
                        + "each pattern of a source list binds its names with the same types";
                    break;
                }
            if (message is null)
                continue;
            _typed.ReportHole(new Diagnostic(DiagnosticCodes.SourcePatternBindingsDiffer, message, DiagnosticSeverity.Error, other.Location)
            {
                Help = "bind the same names in each source, or give the sources that bind otherwise their own arrows",
            }, other, [other]);
            return;
        }
    }

    private void Self(SyntaxView root, BoundType? owner)
    {
        if (!_rootNames.TryGetValue(root, out var names))
            _rootNames[root] = names = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
        names["self"] = owner;
    }

    private void Slot(SyntaxView node, BoundType? slot)
    {
        if (slot is not null) _rootSlots[node] = slot;
    }

    private BoundType? PathSlot(BoundType? owner, IReadOnlyList<string> path)
    {
        var slot = owner;
        foreach (var segment in path)
            slot = slot is null ? null : _analysis.MemberTypeOf(slot, segment);
        return slot;
    }

    private void FieldSlot(SyntaxView value, BoundType owner, IReadOnlyList<string> path)
    {
        Slot(value, PathSlot(owner, path));
        Source(value, FieldSource(owner, path));
    }

    private void BuildSlot(SyntaxView value, BoundType owner, IReadOnlyList<string> path)
    {
        if (path.Count > 1) _pathValues.Add(value);
        FieldSlot(value, owner, path);
    }

    private static string FieldSource(BoundType owner, IReadOnlyList<string> path) =>
        $"field '{string.Join(".", path)}' of '{owner.Name.Head}'";

    private void TargetName(SyntaxView target)
    {
        if (target is CallExpressionSyntax { Target: NameExpressionSyntax head } call)
            _targetCalls[head] = call;
        else if (target is NameExpressionSyntax bare)
            _targetNames.Add(bare);
    }

    private void RowSlot(SyntaxView node, BoundType? slot)
    {
        Slot(node, slot);
        _rowSlots.Add(node);
    }

    private readonly HashSet<SyntaxView> _rowSlots = [];

    private readonly HashSet<SyntaxView> _undefinedSlots = [];
    private readonly HashSet<SyntaxView> _rowComparisons = [];
    private readonly HashSet<SyntaxView> _equalityComparisons = [];

    private readonly Dictionary<SyntaxView, string> _slotSources = new();

    private void Source(SyntaxView node, string? source)
    {
        if (source is not null && !_slotSources.ContainsKey(node)) _slotSources[node] = source;
    }

    private string? SourceOf(SyntaxView node)
    {
        if (_slotSources.TryGetValue(node, out var own))
            return own;
        foreach (var pair in _slotSources)
            if (Holds(pair.Key, node, 0))
                return pair.Value;
        return null;
    }

    private static bool Holds(SyntaxView holder, SyntaxView node, int depth, int limit = 16) =>
        depth < limit && HeldParts(holder).Any(part => part.Equals(node) || Holds(part, node, depth + 1, limit));

    private static IEnumerable<SyntaxView> HeldParts(SyntaxView holder) => holder switch
    {
        SomeExpressionSyntax { Value: { } val } => [val],
        ListExpressionSyntax list => list.Elements,
        VerifyFactSequenceSyntax seq => seq.Elements,
        CallExpressionSyntax repeat when ListBuilders.IsRepeat(repeat) => [repeat.Arguments[0]],
        CallExpressionSyntax added when ListBuilders.AddedTo(added) is var (receiver, item) => [receiver, item],
        // A `map` callback's result is an element of the list it builds.
        CallExpressionSyntax { Target: MemberAccessExpressionSyntax { MemberName: { } member }, Arguments: [LambdaExpressionSyntax { Body: { } body }] }
            when IntrinsicCallSignatures.CollectionOperation(member) is { ResultKind: CollectionResultKind.LambdaList } =>
            SyntaxBlockReturn.LambdaResults(body),
        _ => ResultFlow.Leaves(holder).Where(leaf => !leaf.Equals(holder)),
    };

    private static string CalleeSpelled(string name, string noun) => $"{noun} '{name}'";

    private static string CalleeSpelled(SyntaxView target, string noun) => target switch
    {
        NameExpressionSyntax { Name: { } name } => $"{noun} '{name}'",
        QualifiedNameExpressionSyntax path => $"{noun} '{string.Join(".", path.Parts)}'",
        NamePatternSyntax { Name: { } name } => $"{noun} '{name}'",
        CasePatternSyntax path => $"{noun} '{string.Join(".", path.Parts)}'",
        _ => "the callee",
    };

    private ISet<SyntaxNode> _present = new HashSet<SyntaxNode>(SyntaxByReference.Instance);

    private Dictionary<SourceLocation, (int PartCount, List<int> Segments)>? _guardedPaths;

    private readonly Dictionary<SyntaxView, BoundType> _guardedPrefixes = new();

    private readonly HashSet<SyntaxView> _keepsOption = [];

    private readonly HashSet<SyntaxView> _wantsPayload = [];

    private readonly Dictionary<SyntaxView, BoundType> _narrowedFrom = new();

    private readonly HashSet<SyntaxView> _contextFreeMerges = [];

    private readonly Dictionary<SyntaxView, BoundType?> _unpinnedTypes = new();

    private LetStatementSyntax? _unannotated;

    private readonly HashSet<LetStatementSyntax> _readRefused = [];

    private BoundType Boolean(SyntaxView at) => _analysis.BuiltInType("Boolean", at.Location);

    private void Condition(SyntaxView node, string clause)
    {
        Slot(node, Boolean(node));
        _conditions[node] = clause;
    }

    public static BoundFacts Type(ParsedModule module, ModuleAnalysis analysis, LetStatementSyntax? unannotated = null)
    {
        var onlyFn = analysis.SingleFunction is { } fn && ReferenceEquals(fn.Node.Tree, module.SyntaxTree) ? fn : null;
        var optionRoots = onlyFn is not null
            ? OptionPresence.RootsForFunction(module, onlyFn).ToList()
            : OptionPresence.Roots(module, analysis.BuiltOver.Count > 0 ? analysis.BuiltOver : [module], analysis.TransitionFold).ToList();
        var typer = new HirTyping(module, analysis, onlyFn)
        {
            _unannotated = unannotated,
            _present = OptionPresence.PresentReads(optionRoots),
            _guardedPaths = GuardedPaths.FindCandidates(optionRoots),
        };
        if (onlyFn is null)
            typer.TypeTransitionPatterns();
        var roots = onlyFn is not null
            ? ExpressionRootEnumerator.EnumerateFunction(module, onlyFn).ToList()
            : ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver, analysis.TransitionFold).ToList();
        if (typer._claimScopes.Count > 0)
            roots = roots.ConvertAll(typer.InClaimScope);
        foreach (var root in roots)
            typer.TypeRoot(root);
        if (typer.PinForallBindings())
            foreach (var root in roots.Where(root => typer._forallRoots.ContainsKey(root.Node)))
            {
                typer._typed.RetractHoles(root.Node);
                typer.TypeRoot(root);
            }
        typer.TypeForallBindings(onlyFn);
        typer._typed.IncludeOverloadDiagnostics();
        return typer._typed;
    }

    private VariantDomains.InjectionScope InjectionScope =>
        _injectionScope ??= _analysis.VariantInjectionScope();

    private void TypeRoot(ExpressionRoot root)
    {
        if (root.SecondaryOverload is { } overload)
        {
            var saved = _typed;
            _typed = saved.ForOverload(overload);
            try
            {
                TypeRootCore(root);
            }
            finally
            {
                _typed = saved;
            }
            return;
        }
        TypeRootCore(root);
    }

    private void TypeRootCore(ExpressionRoot root)
    {
        if (root.PredicateSubject is not null && _queryPredicates.TryGetValue(root.Node, out var queryResult))
            root = root with { PredicateSubject = queryResult };
        var sites = new SiteIndex(root, _analysis);
        var env = ImmutableDictionary.Create<string, Symbol>(StringComparer.Ordinal);
        var subjectFields = SubjectMemberBindings.FieldTypes(root.PredicateSubject, _analysis);
        foreach (var name in root.Scope.Keys)
        {
            env = env.SetItem(name, subjectFields.ContainsKey(name) || root.HostFields?.Contains(name) == true
                ? new Symbol.Field(name)
                : Capabilities.Resolve(name) is not null && root.Types?.ContainsKey(name) != true
                    ? new Symbol.Capability(name)
                    : new Symbol.Parameter(name));
        }
        foreach (var field in subjectFields.Keys)
            if (!env.ContainsKey(field))
                env = env.SetItem(field, new Symbol.Field(field));
        var returnSlot = _bodies.TryGetValue(root.Node, out var function)
            ? function.ReturnType is null ? null : _analysis.BindType(function.ReturnType)
            : _returnSlots.TryGetValue(root.Node, out var handlerResult) ? handlerResult : null;
        var rowOwner = _rowOwners.TryGetValue(root.Node, out var owner) ? owner : null;
        var names = _rootNames.TryGetValue(root.Node, out var declared) ? declared : null;
        if (names is not null && _historyReceivers.TryGetValue(root.Node, out var prior) && _typed.TypeOf(prior) is { } carried)
            names[NameExpressionSyntax.HistoryName] = carried;
        if (names is not null)
            foreach (var name in names.Keys)
                if (!env.ContainsKey(name))
                    env = env.SetItem(name, new Symbol.Parameter(name));
        _root = root.Node;
        _reach = Walker.Reach(root.Node);
        _subjectMembers = root.PredicateSubject is null ? null : subjectFields;
        _predicateSubjectType = root.PredicateSubject is null ? null : _analysis.BindPredicateSubject(root.PredicateSubject);
        var pins = new Dictionary<LetStatementSyntax, BoundType>();
        var written = new HashSet<LetStatementSyntax>();
        var settled = new HashSet<LetStatementSyntax>();
        _unpinnedTypes.Clear();
        _readRefused.Clear();
        _readsKnown = false;
        var lets = LetsWithin(root.Node);
        Walker walker;
        Dictionary<SyntaxView, List<SyntaxView>> refusedUnpinned = new();
        Dictionary<SyntaxView, List<SyntaxView>> uninferredUnpinned = new();
        var cycle = 0;
        for (var round = 0; ; round++)
        {
            walker = new Walker(this, sites, returnSlot, rowOwner, names, pins);
            var reader = _reader;
            _reader = reader.With(_typed.RecordedTypeOf, sites.Lets);
            try
            {
                walker.Root(root.Node, env);
            }
            finally
            {
                _reader = reader;
            }
            if (round == 0)
            {
                walker.KeepUnpinnedTypes();
                refusedUnpinned = walker.RefusedConstructions;
                uninferredUnpinned = walker.UninferredConstructions;
            }
            else
                foreach (var late in walker.RefusedConstructions.Where(refused => !refusedUnpinned.ContainsKey(refused.Key))
                             .Concat(uninferredUnpinned.Where(uninferred => _typed.RecordedTypeOf(uninferred.Key) is not null)))
                    written.UnionWith(late.Value.SelectMany(walker.EvidenceLets).Where(settled.Contains));
            var pinned = walker.PinUnfinishedLets(root.Node, pins, written, settled);
            pinned |= !_readsKnown && walker.DeferredUnread;
            _readsKnown = true;
            var reread = walker.ReadRefusedLets(root.Node);
            if (pinned && !reread && round <= lets) continue;
            if (!reread && written.Count == cycle) break;
            cycle = written.Count;
            foreach (var let in pins.Keys.Where(let => !written.Contains(let)).ToList()) pins.Remove(let);
            // The root is typed again from nothing, as in the annotated program.
            ForgetRoundsWithin(root.Node);
            settled.Clear();
            _unpinnedTypes.Clear();
            _readsKnown = false;
            round = -1;
        }
        foreach (var scoped in sites.Lets)
            _typed.RecordLetScope(scoped.Key.Item1, scoped.Key.Item2, scoped.Value);
        var parents = ParentsWithin(root.Node);
        foreach (var read in parents.Keys.Append(root.Node))
            if (_typed.SymbolOf(read) is Symbol.Parameter { Name: var readName }
                && _rootBinders.TryGetValue((root.Node, readName), out var readBinders))
                _typed.RecordRootBinderRead(read.Node, readBinders);
        List<SyntaxNode> Causes(SyntaxView node) =>
            walker.IsItsOwnCause(node) ? [node.Node]
            : walker.RefusesAsAnotherDeclaration(node) ? [OutermostHolder(node, parents).Node]
            : CausesOf(node, root.Node, parents);
        // A bad child route can itself cause a type error in an arm.
        if (walker.FoldErrors is { } foldErrors)
            foreach (var error in foldErrors)
                _typed.ReportHole(new Diagnostic(DiagnosticCodes.InvalidStructuralFold, error.Value, DiagnosticSeverity.Error, error.Key.Location),
                    root.Node.Node, []);
        foreach (var (node, message, code, branchJoin, at) in walker.Causes())
            _typed.ReportHole(new Diagnostic(code, message, DiagnosticSeverity.Error, at ?? node.Location), root.Node.Node,
                Causes(node), walker.IsSlotRefusal(node), branchJoin ? node.Node : null);
        foreach (var (node, cascade) in walker.Holes())
            _typed.RecordHole(node, new BoundFacts.Hole(cascade, Causes(node)));
        if (!_bindingsPinned && _forallRoots.TryGetValue(root.Node, out var forall))
        {
            var open = forall.Block.Bindings.Where(binding => OpenBinding(forall.Function, binding)).ToList();
            var openNames = new HashSet<string>(open.Select(binding => binding.Name).OfType<string>(), StringComparer.Ordinal);
            foreach (var (name, site, type) in walker.ParameterUses(root.Node, openNames))
            {
                var binding = open.Last(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
                if (!_bindingUses.TryGetValue(binding, out var uses)) _bindingUses[binding] = uses = [];
                uses.Add((site, type));
            }
        }
        _typed.RecordScopes(root.Node, [.. sites.Settled(_typed.RecordedTypeOf, _typed.HandlingOf)]);
    }

    private bool _readsKnown;

    private void ForgetRoundsWithin(SyntaxView node)
    {
        var pending = new Stack<SyntaxView>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            _typed.ForgetRound(current);
            foreach (var child in SyntaxWalk.Children(current))
                pending.Push(child);
        }
    }

    private static Dictionary<SyntaxView, SyntaxView> ParentsWithin(SyntaxView root)
    {
        var parents = new Dictionary<SyntaxView, SyntaxView>();
        var pending = new Stack<SyntaxView>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            foreach (var child in SyntaxWalk.Children(node))
            {
                if (parents.ContainsKey(child)) continue;
                parents[child] = node;
                pending.Push(child);
            }
        }
        return parents;
    }

    private static SyntaxView OutermostHolder(SyntaxView node, Dictionary<SyntaxView, SyntaxView> parents)
    {
        var outermost = node;
        for (var at = node; parents.TryGetValue(at, out var parent); at = parent)
            if (Holds(parent, node, 0))
                outermost = parent;
        return outermost;
    }

    private List<SyntaxNode> CausesOf(SyntaxView node, SyntaxView root, Dictionary<SyntaxView, SyntaxView> parents)
    {
        SyntaxView? statement = null;
        for (var at = node; statement is null; )
        {
            if (at is LetStatementSyntax or ReturnStatementSyntax or RejectStatementSyntax or EmitStatementSyntax or IfStatementSyntax or ExpressionStatementSyntax)
                statement = at;
            else if (parents.TryGetValue(at, out var parent))
                at = parent;
            else
                break;
        }
        // A node the walk reached in a rebuilt tree is judged by its root.
        var causes = new List<SyntaxNode> { (statement ?? root).Node };
        var pending = new Stack<SyntaxView>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            switch (_typed.SymbolOf(current))
            {
                case Symbol.Let let:
                    causes.Add(let.Statement.Node);
                    break;
                case Symbol.ArmBinder binder:
                    causes.Add(binder.Binder);
                    break;
                case Symbol.ForallBinder binding:
                    causes.Add(binding.Binding.Node);
                    break;
            }
            foreach (var child in SyntaxWalk.Children(current))
                pending.Push(child);
        }
        return causes;
    }

    private static int LetsWithin(SyntaxView node)
    {
        var count = 0;
        var pending = new Stack<SyntaxView>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is LetStatementSyntax) count++;
            foreach (var child in SyntaxWalk.Children(current))
                pending.Push(child);
        }
        return count;
    }

    private static Diagnostic TypeNotInferred(SyntaxView node, string message) =>
        new Diagnostic(DiagnosticCodes.TypeNotInferred, message, DiagnosticSeverity.Error, node.Location);

    private void TypeForallBindings(FunctionDeclarationSyntax? onlyFn = null)
    {
        if (onlyFn is not null)
        {
            foreach (var block in onlyFn.ForallBlocks)
                foreach (var binding in block.Bindings)
                    TypeForallBinding(binding, ForallBindingTypes.BeforeTyping(binding, onlyFn));
            return;
        }
        foreach (var function in DeclarationsOf(_module).OfType<FunctionDeclarationSyntax>())
            foreach (var block in function.ForallBlocks)
                foreach (var binding in block.Bindings)
                    TypeForallBinding(binding, ForallBindingTypes.BeforeTyping(binding, function));
        foreach (var (declaration, _, transitions, host) in TransitionClaims.Blocks(_module))
        {
            var decoration = _analysis.TransitionFold.Of(declaration);
            foreach (var block in transitions.ForallBlocks)
            {
                if (decoration is { Refused: false })
                {
                    var lent = TransitionClaims.LentEntryOf(block, decoration, IndexCalledBy);
                    foreach (var binding in block.Bindings)
                        TypeForallBinding(binding, TransitionClaims.BindingType(binding, lent?.Parameters, host));
                }
                else
                {
                    var entry = TransitionClaims.EntryOf(block, transitions, decoration is null ? IndexCalledBy : null);
                    foreach (var binding in block.Bindings)
                        TypeForallBinding(binding, TransitionClaims.BindingType(binding, entry, host));
                }
            }
        }
    }

    private void TypeForallBinding(ForallBindingSyntax binding, WrittenType? declared)
    {
        var bound = declared is null
            ? _bindingTypes.TryGetValue(binding, out var inferred) ? inferred : null
            : _analysis.BindType(declared);
        _typed.RecordType(binding, bound);
        if (bound is null && declared is not null)
            _typed.ReportHole(TypeNotInferred(binding, $"the type of `{binding.Name}` cannot be inferred here"), binding, [binding]);
        if (binding.Type is not null)
            _typed.RecordType(binding.Type, _analysis.BindType(binding.Type));
    }

    private sealed class SiteIndex
    {
        private static readonly Dictionary<(SourceLocation, string), ScopeType?> EmptyLets = new(0);

        private readonly ExpressionRoot? _root;
        private readonly ModuleAnalysis _analysis;
        private Dictionary<(SourceLocation, string), ScopeType?>? _lets;
        private readonly Places _syntactic;
        private Places _live;
        private Dictionary<SyntaxView, SyntaxView>? _parents;

        private HashSet<(SyntaxKind, SourceLocation, SourceLocation)>? _stale;
        private Dictionary<SyntaxView, HashSet<(SyntaxKind, SourceLocation, SourceLocation)>>? _pending;
        private HashSet<(SyntaxKind, SourceLocation, SourceLocation)>? _marking;
        private bool _allComputed;
        private bool _all;

        public SiteIndex(ExpressionRoot? root, ModuleAnalysis analysis)
        {
            _root = root;
            _analysis = analysis;
            var sites = root is null ? [] : HirReader.Typing(analysis).Collect(root.Value, analysis, static _ => true);
            _syntactic = new Places(sites);
            _live = _syntactic;
        }

        private Dictionary<SyntaxView, SyntaxView> EnsureParents()
        {
            if (_parents is not null) return _parents;
            _parents = new Dictionary<SyntaxView, SyntaxView>();
            if (_root is { } r) Parent(r.Node);
            return _parents;
        }

        private bool IsAll()
        {
            if (!_allComputed)
            {
                _allComputed = true;
                if (_root is { } r)
                    _all = !r.Scope.ContainsKey("self") && FreeIdentifiers.ReferencesName(r.Node, "self");
            }
            return _all;
        }

        private void Parent(SyntaxView node)
        {
            foreach (var child in SyntaxWalk.Children(node))
            {
                _parents![child] = node;
                Parent(child);
            }
        }

        public Dictionary<(SourceLocation, string), ScopeType?> Lets => _lets ?? EmptyLets;

        public BoundSite? Find(SyntaxView node)
        {
            if (_stale is { Count: > 0 } && (IsAll() || _stale.Contains(Place(node)))) Refresh(node);
            return _live.Find(node);
        }

        public BoundSite? FindSyntactic(SyntaxView node) => _syntactic.Find(node);

        /// <summary>The site of each node of the root, with every <c>let</c> at its type: the sites a retyped
        /// <c>let</c> left stale and nothing looked up again are brought up to date, and a <c>let</c> the walk never
        /// retyped takes the type its value was given, read from <paramref name="known"/>. A root with a <c>match</c>
        /// that <paramref name="handlings"/> settles as handling a rejection is read again, so its arms bind as the
        /// handling says.</summary>
        public IEnumerable<BoundSite> Settled(Func<SyntaxView, BoundType?> known, Func<MatchExpressionSyntax, RejectionHandling?> handlings)
        {
            _handlings = handlings;
            if (_root is { } root)
            {
                SettleLets(root.Node, known);
                if (HandlesARejection(root.Node, handlings))
                {
                    _all = true;
                    _allComputed = true;
                    (_stale ??= []).Add(Place(root.Node));
                }
            }
            if (_stale is { Count: > 0 }) Refresh(looked: null, known);
            return _live.Sites;
        }

        private Func<MatchExpressionSyntax, RejectionHandling?>? _handlings;

        private HirReader Reader(Func<SyntaxView, BoundType?>? known) =>
            HirReader.Typing(_analysis).With(known, Lets).WithHandlings(_handlings);

        private static bool HandlesARejection(SyntaxView node, Func<MatchExpressionSyntax, RejectionHandling?> handlings) =>
            node is MatchExpressionSyntax match && handlings(match) is not null
            || SyntaxWalk.Children(node).Any(child => HandlesARejection(child, handlings));

        private void SettleLets(SyntaxView node, Func<SyntaxView, BoundType?> known)
        {
            HirReader? reader = null;
            Walk(node);
            void Walk(SyntaxView current)
            {
                if (current is BlockSyntax block)
                {
                    var statements = block.Statements;
                    for (var i = 0; i + 1 < statements.Count; i++)
                    {
                        if (statements[i] is not LetStatementSyntax { Name: { } letName, Value: { } letValue } let
                            || (_lets is not null && _lets.ContainsKey((let.Location, letName)))
                            || _live.Find(letValue) is not { } own || _live.Find(statements[i + 1]) is not { } next)
                            continue;
                        reader ??= Reader(known);
                        var inferred = reader.InferLetScopeType(let, own.Scope, own.Types, own.BoundTypes, _analysis);
                        if (SameScopeType(inferred, ScopeTypeOf(next, letName)))
                            continue;
                        // Every node after the `let` has it in scope, not only those that read it: the root is walked
                        // again with the type.
                        (_lets ??= new())[(let.Location, letName)] = inferred;
                        _all = true;
                        _allComputed = true;
                        (_stale ??= []).Add(Place(_root!.Value.Node));
                    }
                }
                foreach (var child in SyntaxWalk.Children(current))
                    Walk(child);
            }
        }

        public void Retype(LetStatementSyntax let, ScopeType? type)
        {
            if (let.Name is not { } letName) return;
            (_lets ??= new())[(let.Location, letName)] = type;
            if (_root is null) return;
            var parents = EnsureParents();
            if (IsAll() || !parents.TryGetValue(let, out var parent) || parent is not BlockSyntax block)
            {
                _all = true;
                _allComputed = true;
                (_stale ??= []).Add(Place(_root.Value.Node));
                return;
            }
            var (mentions, positions) = Mentions(block);
            var names = new HashSet<string>(StringComparer.Ordinal) { letName };
            var pending = new SortedSet<int>();
            void Readers(int after)
            {
                foreach (var name in names)
                    if (mentions.TryGetValue(name, out var at)) pending.UnionWith(at.Where(i => i > after));
            }
            Readers(positions[let]);
            while (pending.Count > 0)
            {
                var i = pending.Min;
                pending.Remove(i);
                var known = names.Count;
                Mark(block.Statements[i], names);
                if (names.Count > known) Readers(i);
            }
        }

        private Dictionary<BlockSyntax, (Dictionary<string, List<int>>, Dictionary<SyntaxView, int>)>? _mentions;

        private (Dictionary<string, List<int>> Mentions, Dictionary<SyntaxView, int> Positions) Mentions(BlockSyntax block)
        {
            _mentions ??= new();
            if (_mentions.TryGetValue(block, out var known)) return known;
            var mentions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var positions = new Dictionary<SyntaxView, int>();
            void Mention(SyntaxView node, int at)
            {
                var name = node switch
                {
                    NameExpressionSyntax identifier => identifier.Name,
                    NamePatternSyntax identifier => identifier.Name,
                    QualifiedNameExpressionSyntax { Parts.Count: > 0 } path => path.Parts[0],
                    CasePatternSyntax { Parts.Count: > 0 } path => path.Parts[0],
                    _ => null,
                };
                if (name is null) { }
                else if (!mentions.TryGetValue(name, out var list)) mentions[name] = [at];
                else if (list[^1] != at) list.Add(at);
                foreach (var child in SyntaxWalk.Children(node)) Mention(child, at);
            }
            var statements = block.Statements.ToList();
            for (var at = 0; at < statements.Count; at++)
            {
                positions[statements[at]] = at;
                Mention(statements[at], at);
            }
            return _mentions[block] = (mentions, positions);
        }

        private void Mark(SyntaxView statement, HashSet<string> names)
        {
            _marking = [];
            if (!Stale(statement, names)) return;
            _pending ??= new();
            if (_pending.TryGetValue(statement, out var places)) places.UnionWith(_marking);
            else _pending[statement] = _marking;
            (_stale ??= []).UnionWith(_marking);
        }

        private bool Stale(SyntaxView node, HashSet<string> names)
        {
            var reads = node switch
            {
                NameExpressionSyntax { Name: { } name } => names.Contains(name),
                NamePatternSyntax { Name: { } name } => names.Contains(name),
                QualifiedNameExpressionSyntax { Parts.Count: > 0 } path => names.Contains(path.Parts[0]),
                CasePatternSyntax { Parts.Count: > 0 } path => names.Contains(path.Parts[0]),
                _ => false,
            };
            List<SyntaxView>? unread = null;
            foreach (var child in SyntaxWalk.Children(node))
                if (Stale(child, names)) reads = true;
                else (unread ??= []).Add(child);
            if (!reads) return false;
            if (node is LetStatementSyntax { Name: { } readName }) names.Add(readName);
            if (Binds(node))
            {
                StaleAll(node);
                return true;
            }
            _marking!.Add(Place(node));
            // A callback beside the value that reads the name takes its parameter from it.
            foreach (var child in unread ?? [])
                StaleBinders(child);
            return true;
        }

        private static bool Binds(SyntaxView node) => node is LambdaExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax;

        private void StaleBinders(SyntaxView node)
        {
            if (Binds(node)) StaleAll(node);
            else
                foreach (var child in SyntaxWalk.Children(node))
                    StaleBinders(child);
        }

        private void StaleAll(SyntaxView node)
        {
            _marking!.Add(Place(node));
            foreach (var child in SyntaxWalk.Children(node))
                StaleAll(child);
        }

        private void Refresh(SyntaxView? looked, Func<SyntaxView, BoundType?>? known = null)
        {
            var reader = Reader(known);
            if (IsAll())
            {
                _stale?.Clear();
                Take(reader.Collect(_root!.Value, _analysis, static _ => true));
                return;
            }
            var parents = EnsureParents();
            _pending ??= new();
            SyntaxView? outer = null;
            for (SyntaxView? at = looked; at is not null; at = parents.TryGetValue(at, out var up) ? up : null)
                if (_pending.ContainsKey(at)) outer = at;
            var statements = _pending.Keys.Where(held => outer is null || held.Equals(outer) || Within(held, outer)).ToList();
            var stale = new HashSet<(SyntaxKind, SourceLocation, SourceLocation)>();
            foreach (var held in statements)
            {
                stale.UnionWith(_pending[held]);
                _stale?.ExceptWith(_pending[held]);
                _pending.Remove(held);
            }
            foreach (var statement in statements)
            {
                if (statements.Any(other => Within(statement, other))) continue;
                var node = statement is LetStatementSyntax { Value: { } heldValue } ? heldValue : statement;
                if (_live.Find(node) is not { } seed) continue;
                // The block's `let`s before the statement that it reads, at the types they hold.
                var reads = new HashSet<string>(StringComparer.Ordinal);
                FreeIdentifiers.CollectHeads(statement, reads);
                var scope = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in seed.Scope) scope[pair.Key] = pair.Value;
                var types = new ScopeTypes(seed.Types, seed.BoundTypes);
                var retyped = new Dictionary<string, ScopeType?>(StringComparer.Ordinal);
                foreach (var before in ((BlockSyntax)parents[statement]).Statements.TakeWhile(s => !s.Equals(statement)))
                    if (before is LetStatementSyntax { Name: { } beforeName } let && reads.Contains(beforeName))
                    {
                        if (_lets is not null && _lets.TryGetValue((let.Location, beforeName), out var type)) retyped[beforeName] = type;
                        else retyped.Remove(beforeName);
                    }
                foreach (var pair in retyped)
                {
                    if (pair.Value is { } type && HirReader.ScopeName(type, _analysis) is { } named) scope[pair.Key] = named;
                    else scope.Remove(pair.Key);
                    types.Set(pair.Key, pair.Value);
                }
                Take(reader.CollectFrom(seed, node, scope, types, _analysis, at => stale.Contains(Place(at))));
            }
        }

        public ScopeType? Reinferred(LetStatementSyntax let)
        {
            if (let.Value is not { } letValue || Find(letValue) is not { } own) return null;
            return HirReader.Typing(_analysis).With(known: null, Lets)
                .InferLetScopeType(let, own.Scope, own.Types, own.BoundTypes, _analysis);
        }

        private void Take(IReadOnlyList<BoundSite> sites)
        {
            if (ReferenceEquals(_live, _syntactic))
                _live = _syntactic.Clone();
            _live.Replace(sites);
        }

        public bool SameScopeType(ScopeType? left, ScopeType? right) =>
            ScopeType.Same(left, right)
            || left is not null && right is not null
            && left.Bind(_analysis) is { } leftType && right.Bind(_analysis) is { } rightType
            && ModuleAnalysis.SameType(leftType, rightType);

        /// <summary>The type <paramref name="name"/> has at <paramref name="site"/>.</summary>
        public static ScopeType? ScopeTypeOf(BoundSite site, string name) =>
            ScopeType.In(name, site.Types, site.BoundTypes);

        private bool Within(SyntaxView node, SyntaxView holder)
        {
            var parents = EnsureParents();
            for (var at = node; parents.TryGetValue(at, out var parent); at = parent)
                if (parent.Equals(holder)) return true;
            return false;
        }

        private static (SyntaxKind, SourceLocation, SourceLocation) Place(SyntaxView node) => (node.Kind, node.Location, node.End);

        private sealed class Places
        {
            private BoundSite? _single;
            private Dictionary<SyntaxView, BoundSite>? _byNode;
            private Dictionary<(SyntaxKind, SourceLocation, SourceLocation), BoundSite>? _byPlace;

            public Places(IReadOnlyList<BoundSite> sites)
            {
                if (sites.Count == 0) return;
                if (sites.Count == 1)
                {
                    _single = sites[0];
                    return;
                }
                _byNode = new Dictionary<SyntaxView, BoundSite>(sites.Count);
                for (var i = 0; i < sites.Count; i++)
                {
                    var site = sites[i];
                    if (!_byNode.ContainsKey(site.Node))
                        _byNode[site.Node] = site;
                }
            }

            private Places(BoundSite? single, Dictionary<SyntaxView, BoundSite>? byNode)
            {
                _single = single;
                _byNode = byNode;
            }

            public Places Clone() =>
                new(_single, _byNode is null ? null : new Dictionary<SyntaxView, BoundSite>(_byNode));

            public IEnumerable<BoundSite> Sites =>
                _byNode is not null ? _byNode.Values
                : _single is { } single ? [single]
                : Array.Empty<BoundSite>();

            public void Replace(IReadOnlyList<BoundSite> sites)
            {
                if (sites.Count == 0) return;
                if (_byNode is null)
                {
                    _byNode = new Dictionary<SyntaxView, BoundSite>(sites.Count + (_single.HasValue ? 1 : 0));
                    if (_single is { } single)
                    {
                        _byNode[single.Node] = single;
                        _single = null;
                    }
                }
                var nodes = new HashSet<SyntaxView>();
                HashSet<(SyntaxKind, SourceLocation, SourceLocation)>? places = _byPlace is not null ? [] : null;
                foreach (var site in sites)
                {
                    if (nodes.Add(site.Node)) _byNode[site.Node] = site;
                    if (_byPlace is not null && places!.Add(Place(site.Node))) _byPlace[Place(site.Node)] = site;
                }
            }

            public BoundSite? Find(SyntaxView node)
            {
                if (_single is { } single)
                {
                    if (single.Node.Equals(node)) return single;
                    return Place(single.Node) == Place(node) ? single : null;
                }
                if (_byNode is null) return null;
                if (_byNode.TryGetValue(node, out var site)) return site;
                if (_byPlace is null)
                {
                    _byPlace = new Dictionary<(SyntaxKind, SourceLocation, SourceLocation), BoundSite>(_byNode.Count);
                    foreach (var s in _byNode.Values)
                    {
                        var p = Place(s.Node);
                        if (!_byPlace.ContainsKey(p))
                            _byPlace[p] = s;
                    }
                }
                return _byPlace.TryGetValue(Place(node), out site) ? site : null;
            }
        }
    }


    private sealed class Walker(
        HirTyping typer, SiteIndex sites, BoundType? returnSlot, FunctionDeclarationSyntax? rowOwner,
        Dictionary<string, BoundType?>? rootNames,
        IReadOnlyDictionary<LetStatementSyntax, BoundType> pins)
    {
        private readonly Dictionary<SyntaxView, BoundType> _expectedAt = new();

        private readonly HashSet<SyntaxView> _functionArguments = [];

        private readonly List<LetStatementSyntax> _unfinishedLets = [];

        private readonly List<LetStatementSyntax> _readMerges = [];

        private readonly HashSet<SyntaxView> _inherited = [];

        private readonly HashSet<SyntaxView> _givenByPeers = [];

        public Dictionary<SyntaxView, List<SyntaxView>> RefusedConstructions { get; } = new();

        public Dictionary<SyntaxView, List<SyntaxView>> UninferredConstructions { get; } = new();

        private int _pinnedValues;

        /// <summary>Whether the walk is below a slot that a peer gives, and below no slot that a declaration writes.</summary>
        private bool _belowPeerSlot;

        private readonly Dictionary<SyntaxView, BoundType?> _peerSlot = new();

        private void Inherit(SyntaxView node)
        {
            if (!_inherited.Add(node)) return;
            foreach (var part in SlotParts(node)) Inherit(part);
        }

        /// <summary>The parts of <paramref name="node"/> that a slot at it types: the results of its branches, and the
        /// parts that give a value it builds its type arguments. A value that writes its instance has none.</summary>
        private IEnumerable<SyntaxView> SlotParts(SyntaxView node) => node switch
        {
            TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax or ExpressionStatementSyntax =>
                ResultFlow.Leaves(node).Where(leaf => !leaf.Equals(node)),
            ListExpressionSyntax list => list.Elements,
            VerifyFactSequenceSyntax seq => seq.Elements,
            ConstructExpressionSyntax map when OpenMap(map) =>
                map.Assignments.SelectMany(entry => new[] { entry.Key, entry.Value }.OfType<SyntaxView>()),
            ConstructExpressionSyntax { Type: { } openType } open when OpenGeneric(open) is not null =>
                ParameterisedFields(open.Assignments, _analysis.ConstructFields(openType)),
            ConstructExpressionSyntax brace when GenericBraceVariant(brace, null) is { } variant =>
                ParameterisedFields(brace.Assignments, GenericPayloadOf(variant)),
            SomeExpressionSyntax { Value: { } someVal } => [someVal],
            CallExpressionSyntax call when GenericVariant(call) is { } positional =>
                typer.WritesItsInstance(call.Target) ? []
                    : call.Arguments.Where((argument, i) => GenericPayloadOf(positional) is { } payload && i < payload.Count
                        && _analysis.BindType(payload[i].Type) is { } declared && MentionsTypeParameter(declared)),
            CallExpressionSyntax { Target: MemberAccessExpressionSyntax { Object: { } receiver } } builder
                when CalledMember(builder.Target) is "add" or "set" && OpenBuilder(receiver) =>
                builder.Arguments.Prepend(receiver),
            CallExpressionSyntax when ListBuilders.AddedTo(node) is var (built, added) => [built, added],
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: ["List", "Repeat"] }, Arguments: [var repeated, _] } =>
                [repeated],
            CallExpressionSyntax { Arguments: [var seed, LambdaExpressionSyntax { Parameters.Count: 2, Body: { } stepBody }] } fold
                when CalledMember(fold.Target) == "fold" => [seed, stepBody],
            CallExpressionSyntax { Arguments: [LambdaExpressionSyntax { Body: { } mappedBody }] } mapped
                when CalledMember(mapped.Target) == "map" => [mappedBody],
            _ => [],
        };

        private IEnumerable<SyntaxView> ParameterisedFields(
            IEnumerable<FieldAssignmentSyntax> assignments, IReadOnlyList<VariantField>? fields) =>
            assignments.Where(assignment => assignment.Path.Count == 1 && assignment.Value is not null
                && fields?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared))
                .Select(assignment => assignment.Value!);

        private IReadOnlyList<VariantField>? GenericPayloadOf(Symbol.Variant variant) =>
            _analysis.VariantDomainOf(_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner, typer.InjectionScope)
                ?.PayloadOf(variant.Name);

        private bool DeclaredReceiver(SyntaxView receiver, ImmutableDictionary<string, Symbol> env) => receiver switch
        {
            NameExpressionSyntax { Name: { } name } id => DeclaredName(_typed.SymbolOf(id) ?? env.GetValueOrDefault(name), id, env),
            QualifiedNameExpressionSyntax path => DeclaredPath(path.Parts, path, env),
            MemberAccessExpressionSyntax { Object: { } obj, MemberName: { } member } =>
                !ParameterisedMember(_typed.TypeOf(obj), member)
                || DeclaredReceiver(obj, env),
            CallExpressionSyntax call when CallsAFunction(call) => true,
            CallExpressionSyntax { Target: { } target } call when TakesFromReceiver(call) && DeclaredCallReceiver(target, env) is { } inner =>
                inner,
            _ => false,
        };

        private bool CallsAFunction(CallExpressionSyntax call) =>
            CalledFunction(call) is not null
            || call.Target is MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax { Parts.Count: > 1 }
               && CalledMember(call.Target) is { } name
               && IntrinsicCallSignatures.CollectionOperation(name) is null
               && _typed.SymbolOf(call.Target) is not Symbol.Variant and not Symbol.BuiltIn
               && typer.FunctionSymbol(name) is not null;

        private bool TakesFromReceiver(CallExpressionSyntax call) =>
            call.Target is not null
            && CalledFunction(call) is null && IntrinsicMember(call.Target) is { Name: var name, Receiver: not null }
            && _typed.SymbolOf(call.Target) is not Symbol.BuiltIn
            && IntrinsicCallSignatures.CollectionOperation(name)?.ResultKind is null
                or CollectionResultKind.Receiver or CollectionResultKind.Walk or CollectionResultKind.ReduceElement
                or CollectionResultKind.ElementOption or CollectionResultKind.MapKeys or CollectionResultKind.MapValues;

        private readonly Dictionary<SyntaxNode, SyntaxView> _binderSubjects = new(SyntaxByReference.Instance);

        /// <summary>A binding is out of scope in its own value and subject, so each step removes its name from <paramref name="env"/>.
        /// An undefined name that a later binding takes would otherwise lead back to itself.</summary>
        private bool DeclaredName(Symbol? symbol, SyntaxView node, ImmutableDictionary<string, Symbol> env) => symbol switch
        {
            Symbol.Let { Name: var name, Statement: { TypeAnnotation: null, Value: { } letValue } } =>
                !letValue.Equals(node) && DeclaredReceiver(letValue, env.Remove(name)),
            Symbol.LambdaParam { Lambda: var lambda, Index: var index } => !_inferredParameters.Contains((lambda, index)),
            Symbol.ArmBinder { Name: var name, Binder: var binder } =>
                !_binderSubjects.TryGetValue(binder, out var subject) || DeclaredReceiver(subject, env.Remove(name)),
            _ => true,
        };

        private bool DeclaredPath(IReadOnlyList<string> parts, SyntaxView node, ImmutableDictionary<string, Symbol> env)
        {
            if (parts.Count == 0) return true;
            if (parts.Count == 1) return DeclaredName(env.GetValueOrDefault(parts[0]), node, env);
            if (!ValueHead(parts, env, _current) || !env.TryGetValue(parts[0], out var head)) return true;
            var owner = parts.Count == 2
                ? SymbolType(head, node)
                : typer.ResolvePath([.. parts.Take(parts.Count - 1)], env, _current) is { } prefix ? SymbolType(prefix, node) : null;
            return !ParameterisedMember(owner, parts[^1]) || DeclaredPath([.. parts.Take(parts.Count - 1)], node, env);
        }

        private bool ParameterisedMember(BoundType? owner, string member)
        {
            if (owner is null || _analysis.ResolveBaseType(owner)?.Base is not { } resolved) return true;
            var (fields, parameters) = _analysis.DeclarationOf(resolved)?.Declaration switch
            {
                RecordDeclarationSyntax record => (record.Fields, record.TypeParams),
                _ => (null, null),
            };
            if (fields is null || parameters is null) return true;
            return parameters.Count > 0
                && (fields.FirstOrDefault(field => field.Name == member) is not { Type: { } declaredType } || NamesAny(declaredType, parameters));
        }

        private static bool NamesAny(TypeReferenceSyntax type, IReadOnlyList<string> names) =>
            type.Name is { } name && names.Contains(name, StringComparer.Ordinal)
            || type.TypeArgs.Any(argument => NamesAny(argument, names));

        private bool KeepsElement(CallExpressionSyntax call) =>
            call.Target is not null
            && CalledFunction(call) is null && IntrinsicMember(call.Target) is { Name: var name, Receiver: not null }
            && IntrinsicCallSignatures.CollectionOperation(name) is
                { ResultKind: CollectionResultKind.Receiver or CollectionResultKind.Walk };

        private bool? DeclaredCallReceiver(SyntaxView target, ImmutableDictionary<string, Symbol> env) => target switch
        {
            MemberAccessExpressionSyntax { Object: { } obj } => DeclaredReceiver(obj, env),
            QualifiedNameExpressionSyntax { Parts.Count: >= 2 } path => DeclaredPath([.. path.Parts.Take(path.Parts.Count - 1)], path, env),
            _ => null,
        };

        private readonly HashSet<(LambdaExpressionSyntax Lambda, int Index)> _inferredParameters = [];

        private void Parameterised(LambdaExpressionSyntax callback, int index, bool declared)
        {
            if (declared) _inferredParameters.Remove((callback, index));
            else _inferredParameters.Add((callback, index));
        }

        private static bool OpenBuilder(SyntaxView receiver) => receiver switch
        {
            ListExpressionSyntax { Elements.Count: 0 } => true,
            VerifyFactSequenceSyntax { Elements.Count: 0 } => true,
            ConstructExpressionSyntax map when OpenMap(map) && map.Assignments.Count == 0 => true,
            CallExpressionSyntax { Target: MemberAccessExpressionSyntax { Object: { } inner } } call
                when CalledMember(call.Target) is "add" or "set" => OpenBuilder(inner),
            _ => false,
        };

        public bool PinUnfinishedLets(SyntaxView root, Dictionary<LetStatementSyntax, BoundType> pins, HashSet<LetStatementSyntax> written,
            HashSet<LetStatementSyntax> settled)
        {
            if (_unfinishedLets.Count == 0 && _readMerges.Count == 0) return false;
            var uses = new Dictionary<LetStatementSyntax, List<(SyntaxView Site, BoundType Type)>>();
            var peers = new HashSet<SyntaxView>();
            var open = new HashSet<LetStatementSyntax>();
            var unfinished = new HashSet<LetStatementSyntax>(_unfinishedLets);
            var origins = new Dictionary<LetStatementSyntax, LetStatementSyntax>();
            LetStatementSyntax Origin(LetStatementSyntax let)
            {
                var path = new List<LetStatementSyntax>();
                var at = let;
                while (!origins.ContainsKey(at) && ChainedLet(at, unfinished) is { } source) { path.Add(at); at = source; }
                var origin = origins.TryGetValue(at, out var known) ? known : at;
                origins[at] = origin;
                foreach (var link in path) origins[link] = origin;
                return origin;
            }
            // A use that waits stops a peer of any `let` of its chain.
            var waiting = new Dictionary<LetStatementSyntax, List<SyntaxView>>();
            var frames = new List<(ConstructExpressionSyntax Holder, SyntaxView Field)>();
            var waits = new List<(LetStatementSyntax Let, LetStatementSyntax Other)>();
            // The `let`s whose value holds a use that waits.
            var enclosing = new List<LetStatementSyntax>();
            var holding = new HashSet<LetStatementSyntax>();
            IEnumerable<LetStatementSyntax> Inside(SyntaxView value) => value is ConstructExpressionSyntax inner
                ? inner.Assignments.Where(assignment => assignment.Value is not null && _givenByPeers.Contains(assignment.Value))
                    .SelectMany(assignment => Inside(assignment.Value!))
                : EvidenceLets(value);
            var parametersAt = new Dictionary<SyntaxView, HashSet<string>>();
            var evidenceAt = new Dictionary<SyntaxView, List<LetStatementSyntax>>();
            HashSet<string> ParametersAt(ConstructExpressionSyntax holder, SyntaxView value) => parametersAt.TryGetValue(value, out var known)
                ? known : parametersAt[value] = new HashSet<string>(FieldParameters(holder, value), StringComparer.Ordinal);
            IEnumerable<LetStatementSyntax> Waited(LetStatementSyntax let, SyntaxView beside) =>
                (evidenceAt.TryGetValue(beside, out var known) ? known : evidenceAt[beside] = Inside(beside).Where(unfinished.Contains).ToList())
                .Where(other => !other.Equals(let));
            void Visit(SyntaxView node, SyntaxView? parent, SyntaxView? grandparent, bool givenByPeers, ConstructExpressionSyntax? construct)
            {
                var framed = _givenByPeers.Contains(node) && construct is not null;
                if (framed) frames.Add((construct!, node));
                if (node is LetStatementSyntax statement) enclosing.Add(statement);
                givenByPeers |= _givenByPeers.Contains(node);
                if (node is NameExpressionSyntax && _typed.SymbolOf(node) is Symbol.Let { Statement: var let }
                    && (_unfinishedLets.Any(candidate => candidate.Equals(let))
                        || _readMerges.Any(candidate => candidate.Equals(let))))
                {
                    if (UseType(node, parent, grandparent) is { } type)
                    {
                        if (!uses.TryGetValue(let, out var list)) uses[let] = list = [];
                        list.Add((node, type));
                        if (!(_expectedAt.TryGetValue(node, out var slot) && !Unfinished(slot))
                            || givenByPeers && _inherited.Contains(node))
                            peers.Add(node);
                    }
                    else
                    {
                        if (!givenByPeers) open.Add(let);
                        var waited = (givenByPeers ? frames : []).SelectMany(frame =>
                                frame.Holder.Assignments.Where(other => other.Value is not null && !other.Value.Equals(frame.Field)
                                    && ParametersAt(frame.Holder, other.Value).Overlaps(ParametersAt(frame.Holder, frame.Field)))
                                .SelectMany(other => Waited(let, other.Value!)))
                            .Concat(parent is BinaryExpressionSyntax { Operator: "==" or "!=", Left: { } eqL, Right: { } eqR }
                                ? Waited(let, eqL.Equals(node) ? eqR : eqL) : [])
                            .Concat(parent is MemberAccessExpressionSyntax { MemberName: "add" or "set" } && grandparent is CallExpressionSyntax call
                                ? call.Arguments.SelectMany(argument => Waited(let, argument)) : [])
                            .ToList();
                        if (waited.Count > 0)
                        {
                            (waiting.TryGetValue(Origin(let), out var waitSites) ? waitSites : waiting[Origin(let)] = []).Add(node);
                            holding.UnionWith(enclosing);
                        }
                        waits.AddRange(waited.Select(other => (let, other)));
                    }
                }
                var inner = node as ConstructExpressionSyntax ?? construct;
                foreach (var child in SyntaxWalk.Children(node)) Visit(child, node, parent, givenByPeers, inner);
                if (framed) frames.RemoveAt(frames.Count - 1);
                if (node is LetStatementSyntax) enclosing.RemoveAt(enclosing.Count - 1);
            }
            Visit(root, null, null, false, null);
            foreach (var let in _readMerges.Where(uses.ContainsKey))
                if (let.Value is { } letVal)
                    foreach (var merge in ReadMerges(letVal))
                        _typed.RecordReadMerge(merge);
            var chainOf = new Dictionary<LetStatementSyntax, LetStatementSyntax>();
            var chains = new Dictionary<LetStatementSyntax, (List<LetStatementSyntax> Members, List<(SyntaxView Site, BoundType Type)> Uses)>();
            foreach (var chain in _unfinishedLets.GroupBy(Origin).Where(chain => chain.Skip(1).Any()))
            {
                var links = new HashSet<SyntaxView>(chain.Select(member => member.Value).OfType<SyntaxView>());
                var shared = chain.SelectMany(member => uses.TryGetValue(member, out var list) ? list : [])
                    .Where(use => !links.Contains(use.Site))
                    .OrderBy(use => use.Site.Location.Line).ThenBy(use => use.Site.Location.Column).ToList();
                if (DistinctTypes(shared).Count < 2) continue;
                chains[chain.Key] = (chain.ToList(), shared);
                foreach (var member in chain) chainOf[member] = chain.Key;
            }
            // Only a new pin is progress, so the rounds reach a fixed point.
            bool Pin(LetStatementSyntax let, BoundType pin, bool atTwoTypes, bool settles)
            {
                var progress = !pins.TryGetValue(let, out var pinned) || !ModuleAnalysis.SameType(pinned, pin);
                pins[let] = pin;
                if (atTwoTypes) written.Add(let);
                else if (settles) settled.Add(let);
                return progress;
            }
            var found = false;
            var deferred = new List<(LetStatementSyntax Let, BoundType Pin, bool AtTwoTypes, SyntaxView Site)>();
            foreach (var let in _unfinishedLets)
            {
                var inChain = chainOf.TryGetValue(let, out var first);
                if (inChain && !first!.Equals(let)) continue;
                var list = inChain ? chains[let].Uses : uses.TryGetValue(let, out var own) ? own : null;
                if (list is null) continue;
                var distinct = DistinctTypes(list);
                if ((distinct.Count == 1 ? distinct[0].Type : WrittenTypeOf(list, peers)) is { } pin)
                {
                    var typing = Typing(list, peers);
                    if (peers.Contains(typing.Site) && waiting.TryGetValue(Origin(let), out var waitSites)
                        && waitSites.Any(site => (site.Location.Line, site.Location.Column).CompareTo((typing.Site.Location.Line, typing.Site.Location.Column)) < 0)
                        || holding.Contains(let))
                    {
                        deferred.Add((let, pin, distinct.Count > 1, typing.Site));
                        continue;
                    }
                    found |= Pin(let, pin, distinct.Count > 1, list.Any(use => !peers.Contains(use.Site)) || !open.Contains(let));
                    continue;
                }
                var origin = Origin(let);
                if (inChain)
                    foreach (var member in chains[let].Members)
                    {
                        if (member.Value is { } memberVal) _typed.RecordUsedAtTwoTypes(memberVal);
                    }
                else
                    for (var link = let; link is not null; link = ChainedLet(link, unfinished))
                        if (link.Value is { } linkVal) _typed.RecordUsedAtTwoTypes(linkVal);
                if (origin.Value is not { } originVal) continue;
                var at = _holes.FindIndex(hole => hole.Node.Equals(originVal));
                if (at >= 0) Retract(at, at + 1);
                if (SiblingJoin(list.Select(use => (use.Site, use.Type)).ToList(), _analysis) is { } refusal)
                {
                    var previous = _holes.FindIndex(hole => hole.Node.Equals(refusal.Other));
                    if (previous >= 0) Retract(previous, previous + 1);
                    Hole(refusal.Other, SiblingJoinMessage(refusal.Pair), DiagnosticCodes.DistinctAliasMixing);
                    Hole(originVal, null);
                    continue;
                }
                Hole(originVal, $"`{SyntaxSpelling.Spell(originVal)}` is used as "
                    + string.Join(" and as ", distinct.Take(2).Select(use =>
                        $"`{use.Type.Name.Format()}` at {use.Site.Location.Line}:{use.Site.Location.Column}"))
                    + $", which are not one type. State it: `let {origin.Name}: … = …`");
            }
            if (found) return true;
            // A `let` whose value names another unfinished `let` waits with it.
            void Named(LetStatementSyntax owner, SyntaxView node)
            {
                if (node is NameExpressionSyntax && _typed.SymbolOf(node) is Symbol.Let { Statement: var other }
                    && !other.Equals(owner) && unfinished.Contains(other))
                    waits.Add((owner, other));
                foreach (var child in SyntaxWalk.Children(node)) Named(owner, child);
            }
            foreach (var let in _unfinishedLets)
                if (let.Value is { } val) Named(let, val);
            var group = new Dictionary<LetStatementSyntax, LetStatementSyntax>();
            LetStatementSyntax Group(LetStatementSyntax let) => group.TryGetValue(let = Origin(let), out var up) && !up.Equals(let) ? group[let] = Group(up) : let;
            foreach (var (let, other) in waits) if (!Group(let).Equals(Group(other))) group[Group(let)] = Group(other);
            foreach (var connected in deferred.GroupBy(each => Group(each.Let)))
                foreach (var (let, pin, atTwoTypes, _) in connected.OrderBy(each => holding.Contains(each.Let)).ThenBy(each => each.Site.Location.Line).ThenBy(each => each.Site.Location.Column))
                    if (Pin(let, pin, atTwoTypes, settles: false)) { found = true; break; }
            return found;
        }

        private static List<(SyntaxView Site, BoundType Type)> DistinctTypes(List<(SyntaxView Site, BoundType Type)> uses)
        {
            var distinct = new List<(SyntaxView Site, BoundType Type)>();
            foreach (var use in uses)
                if (!distinct.Any(seen => ModuleAnalysis.SameType(seen.Type, use.Type)))
                    distinct.Add(use);
            return distinct;
        }

        private BoundType? WrittenTypeOf(List<(SyntaxView Site, BoundType Type)> uses, HashSet<SyntaxView> peers)
        {
            var typing = Typing(uses, peers);
            foreach (var use in uses)
                if (!ModuleAnalysis.SameType(use.Type, typing.Type) && SiblingJoin([typing, use], _analysis) is null)
                    return null;
            return typing.Type;
        }

        private IEnumerable<string> FieldParameters(ConstructExpressionSyntax construct, SyntaxView value)
        {
            static IEnumerable<string> Parameters(BoundType type) =>
                type.Identity is BoundTypeIdentity.TypeParameter parameter ? [parameter.Name] : type.TypeArguments.SelectMany(Parameters);
            var fields = GenericBraceVariant(construct, null) is { } variant
                ? GenericPayloadOf(variant)
                : construct.Type is { } t ? _analysis.ConstructFields(t) : null;
            return construct.Assignments.FirstOrDefault(assignment => assignment.Path.Count == 1 && assignment.Value?.Equals(value) == true) is { } at
                && fields?.FirstOrDefault(declared => declared.Name == at.Path[0]) is { } field && _analysis.BindType(field.Type) is { } type
                ? Parameters(type)
                : [];
        }

        private static (SyntaxView Site, BoundType Type) Typing(List<(SyntaxView Site, BoundType Type)> uses, HashSet<SyntaxView> peers)
        {
            var typing = uses.FirstOrDefault(use => !peers.Contains(use.Site));
            return typing.Site is null ? uses[0] : typing;
        }

        public IEnumerable<LetStatementSyntax> EvidenceLets(SyntaxView value) => value switch
        {
            NameExpressionSyntax when _typed.SymbolOf(value) is Symbol.Let { Statement: var let } => [let],
            ListExpressionSyntax list => list.Elements.SelectMany(EvidenceLets),
            VerifyFactSequenceSyntax seq => seq.Elements.SelectMany(EvidenceLets),
            SomeExpressionSyntax { Value: { } val } => EvidenceLets(val),
            TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax => ResultFlow.Leaves(value).SelectMany(EvidenceLets),
            _ => [],
        };

        private LetStatementSyntax? ChainedLet(LetStatementSyntax let, HashSet<LetStatementSyntax> unfinished) =>
            let.Value is NameExpressionSyntax && _typed.SymbolOf(let.Value) is Symbol.Let { Statement: var source }
            && !source.Equals(let) && unfinished.Contains(source)
                ? source
                : null;

        public List<(string Name, SyntaxView Site, BoundType Type)> ParameterUses(SyntaxView root, HashSet<string> names)
        {
            var found = new List<(string, SyntaxView, BoundType)>();
            void Visit(SyntaxView node, SyntaxView? parent, SyntaxView? grandparent)
            {
                if (node is NameExpressionSyntax { Name: { } name } && names.Contains(name) && _typed.SymbolOf(node) is Symbol.Parameter
                    && UseType(node, parent, grandparent) is { } type)
                    found.Add((name, node, type));
                foreach (var child in SyntaxWalk.Children(node)) Visit(child, node, parent);
            }
            Visit(root, null, null);
            return found;
        }

        private BoundType? UseType(SyntaxView use, SyntaxView? parent, SyntaxView? grandparent)
        {
            if (_expectedAt.TryGetValue(use, out var slot) && !Unfinished(slot)) return slot;
            if (parent is MemberAccessExpressionSyntax { MemberName: "add", Object: { } addObj } member && addObj.Equals(use)
                && grandparent is CallExpressionSyntax { Arguments: [var item], Target: { } addTarget } && addTarget.Equals(member)
                && _typed.TypeOf(item) is { } element && !Unfinished(element))
                return _analysis.BuiltInType("List", [element], use.Location);
            if (parent is MemberAccessExpressionSyntax { MemberName: "set", Object: { } setObj } setter && setObj.Equals(use)
                && grandparent is CallExpressionSyntax { Arguments: [var key, var value], Target: { } setTarget } && setTarget.Equals(setter)
                && _typed.TypeOf(key) is { } keyType && !Unfinished(keyType)
                && _typed.TypeOf(value) is { } valueType && !Unfinished(valueType))
                return _analysis.BuiltInType("Map", [keyType, valueType], use.Location);
            if (parent is BinaryExpressionSyntax { Operator: "==" or "!=", Left: { } eqL, Right: { } eqR }
                && _typed.TypeOf(eqL.Equals(use) ? eqR : eqL) is { } other
                && !Unfinished(other))
                return other;
            return null;
        }

        private readonly ModuleAnalysis _analysis = typer._analysis;
        private readonly BoundFacts _typed = typer._typed;
        private BoundSite? _current;
        private readonly Dictionary<(LambdaExpressionSyntax Lambda, int Index), BoundType?> _lambdaHints = new();
        private readonly Dictionary<SyntaxView, BoundType> _foldAccumulators = new();

        private readonly record struct SelectorSlot(BoundType Result, CollectionResultKind Kind, BoundType? Grouped = null);
        private readonly Dictionary<SyntaxView, SelectorSlot> _selectorSlots = new();

        private readonly Dictionary<SyntaxView, BoundType> _genericRowInstances = new();

        private readonly HashSet<SyntaxView> _callTargets = [];

        private static bool SlotBuiltSeed(SyntaxView seed) =>
            LiteralShapes.IsIntegerLiteralSeed(seed) || NumericNarrowingAnalyzer.SeedTakesTheSlot(seed);

        private BoundType? FoldAccumulator(CallExpressionSyntax fold, SyntaxView seed, BoundType? expected, BoundType? receiver)
        {
            if (_analysis.FoldSlotOf(fold) is { } slot) return slot;
            if (expected is not null && SlotBuiltSeed(seed)
                && _analysis.ResolveBaseType(expected)?.Base.Name.Head is not ("Integer" or "Decimal" or "Rational"))
                return _analysis.ResolveBaseType(expected) is { AliasHops: > 0, Base: var unaliased } ? unaliased : expected;
            if (!LiteralShapes.IsIntegerLiteralSeed(seed)) return _typed.TypeOf(seed);
            var integer = _analysis.BuiltInType("Integer", seed.Location);
            return _current is { } site
                   && IntrinsicCallSignatures.CollectionOperation("fold") is { } contract
                   && receiver is not null
                   && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _analysis)?.Element is { } element
                   && typer.Reader.FoldCallbackResult(
                       fold.Arguments, contract, integer, element, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                       is { Identity: BoundTypeIdentity.BuiltIn { Name: "Decimal" or "Rational" } } wider
                ? wider
                : integer;
        }
        private readonly Dictionary<LambdaExpressionSyntax, BoundType> _lambdaResults = new();

        /// <summary>Why each lambda is refused as a whole: its operation passes another number of values, or it is an
        /// argument that no operation calls. Each is its own cause, whatever its body holds.</summary>
        private readonly Dictionary<LambdaExpressionSyntax, string> _refusedCallbacks = new();

        private bool IsRefusedCallback(SyntaxView node) =>
            node is LambdaExpressionSyntax lambda && _refusedCallbacks.ContainsKey(lambda);

        private readonly Dictionary<SyntaxView, string> _unpinnedVariants = new();

        private readonly HashSet<SyntaxView> _twoReadings = [];
        private readonly record struct ReportedHole(
            SyntaxView Node, string? Message, string Code, bool BranchJoin = false, SourceLocation? At = null);
        private readonly List<ReportedHole> _holes = [];
        private readonly HashSet<SyntaxNode> _holeNodes = new(SyntaxByReference.Instance);

        private bool ForeignBareVariant(SyntaxView node, BoundType? expected) =>
            expected is not null
            && (node switch
            {
                NameExpressionSyntax id => typer._typed.SymbolOf(id) as Symbol.Variant,
                CallExpressionSyntax { Target: NameExpressionSyntax target } => typer._typed.SymbolOf(target) as Symbol.Variant,
                ConstructExpressionSyntax { Type: { Name: { } name } type } when name.IndexOf('.') < 0
                    && _analysis.ConstructType(type) is null => typer.VariantOf(name, null) as Symbol.Variant,
                _ => null,
            }) is { } variant
            && _analysis.VariantDomainOf(expected, typer.InjectionScope) is { } domain
            && !domain.Declares(variant.Name);

        private IReadOnlyList<VariantField>? PayloadOf(Symbol.Variant variant) =>
            _analysis.VariantDomainOf(variant.Owner, typer.InjectionScope)?.PayloadOf(variant.Name) is { Count: > 0 } payload
                ? payload
                : null;

        private void PayloadHole(SyntaxView node, IReadOnlyList<VariantField> payload)
        {
            var spelled = SyntaxSpelling.Spell(node);
            var written = payload.Count == 1
                ? $"{spelled}(…)"
                : $"{spelled} {{ {string.Join(", ", payload.Select(f => $"{f.Name}: …"))} }}";
            Hole(node, $"`{spelled}` carries a payload, so it is no value on its own: write `{written}`");
        }

        private bool ReadsAnUnimportedField(SyntaxView node)
        {
            (BoundType? Owner, string? Name) read = node switch
            {
                MemberAccessExpressionSyntax { Object: { } obj } access => (_typed.TypeOf(obj), access.MemberName),
                MemberAccessPatternSyntax { Object: { } obj } access => (_typed.TypeOf(obj), access.MemberName),
                _ when _typed.SymbolOf(node) is Symbol.Member member => (member.Owner, member.Name),
                _ => (null, null),
            };
            var (owner, name) = read;
            return owner?.Identity is BoundTypeIdentity.Declared declared
                && string.Equals(declared.ModuleName, _analysis.Module.Name, StringComparison.Ordinal)
                && ModuleSyntax.Of(_analysis.Module.SyntaxTree) is { } moduleSyntax
                && moduleSyntax.Declarations.Any(declaration => declaration is RecordDeclarationSyntax record
                    && record.Name == declared.Name
                    && record.Fields.Any(f => f.Name == name
                        && f.Type?.Name is { } fieldTypeName
                        && ImportSuggestions.IsUnimported(fieldTypeName, _analysis)));
        }

        /// <summary>Whether <paramref name="node"/> is written through an import qualifier whose list leaves out the type
        /// it names, or through a module name an import alias replaces; the undefined-reference rule reports both with
        /// their fix.</summary>
        private bool NamesALeftOutType(SyntaxView node)
        {
            IReadOnlyList<string>? parts = node switch
            {
                QualifiedNameExpressionSyntax path => path.Parts,
                CasePatternSyntax pattern => pattern.Parts,
                ConstructExpressionSyntax { Type.Name: { } name } => name.Split('.'),
                RecordPatternSyntax { Type.Name: { } name } => name.Split('.'),
                _ => null,
            };
            return parts is { Count: >= 2 }
                && (_analysis.LeftOutQualifier(parts) is not null || _analysis.AliasesReplacing(parts).Count > 0);
        }

        private void Hole(SyntaxView node, string? message, string code = DiagnosticCodes.TypeNotInferred,
            bool branchJoin = false, SourceLocation? at = null)
        {
            if (_holeNodes.Add(node.Node)) _holes.Add(new(node, message, code, branchJoin, at));
        }

        private void SlotHole(SyntaxView node, (string Code, string Message) refusal)
        {
            Hole(node, refusal.Message, refusal.Code);
            if (refusal.Code is DiagnosticCodes.ScalarSlotTypeMismatch or DiagnosticCodes.DeclaredTypeMismatch) _slotRefusals.Add(node);
        }

        private readonly HashSet<SyntaxView> _slotRefusals = [];

        public bool IsSlotRefusal(SyntaxView node) => _slotRefusals.Contains(node);

        private readonly HashSet<SyntaxView> _mapJoins = [];

        private readonly Dictionary<SyntaxView, List<string>> _moreSiblingRefusals = new();

        private void SiblingHole(SyntaxView node, string message)
        {
            if (_holeNodes.Add(node.Node))
            {
                _holes.Add(new(node, message, DiagnosticCodes.DistinctAliasMixing));
                return;
            }
            var held = _holes.FindIndex(hole => hole.Node.Equals(node));
            if (held < 0 || _holes[held].Code != DiagnosticCodes.DistinctAliasMixing || _holes[held].Message == message)
                return;
            if (!_moreSiblingRefusals.TryGetValue(node, out var more))
                _moreSiblingRefusals[node] = more = [];
            if (!more.Contains(message, StringComparer.Ordinal))
                more.Add(message);
        }

        private string? SubjectPathOf(SyntaxView operand, ImmutableDictionary<string, Symbol> env)
        {
            IReadOnlyList<string>? parts = operand switch
            {
                NameExpressionSyntax { Name: { } name } => [name],
                QualifiedNameExpressionSyntax path => path.Parts,
                _ => null,
            };
            return parts is [var head, ..]
                && typer.ReadsSubjectMember(head, env)
                && _typed.SymbolOf(operand) is Symbol.Field or Symbol.Member
                    ? string.Join(".", parts)
                    : null;
        }

        private void BooleanCondition(SyntaxView node, BoundType? type, string clause)
        {
            if (type is null
                || _analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" })
                return;
            var message = $"{char.ToUpperInvariant(clause[0])}{clause[1..]} must be a `Boolean`, but "
                + (clause == "an `if` condition" && ResultFlow.Branches(node)
                    ? $"this expression has the type `{type.Name.Format()}`"
                    : $"`{SyntaxSpelling.Spell(node)}` has the type `{type.Name.Format()}`");
            var misfit = _holes.FindIndex(hole => hole.Node.Equals(node)
                && hole.Code == DiagnosticCodes.ScalarSlotTypeMismatch);
            if (misfit >= 0)
                _holes[misfit] = new(node, message, DiagnosticCodes.TypeMismatch);
            else
                Hole(node, message, DiagnosticCodes.TypeMismatch);
        }

        private void UnpinnedNotesWithin(IReadOnlyList<SyntaxView> elements)
        {
            for (var i = 0; i < _holes.Count; i++)
                if (_holes[i].Message is { } message && _unpinnedVariants.TryGetValue(_holes[i].Node, out var note) && message == note
                    && !_mapJoins.Contains(_holes[i].Node) && !_ownJoinRefusals.Contains(_holes[i].Node)
                    && _holes[i].Node is not ConstructExpressionSyntax { Assignments.Count: 0 }
                    && elements.Any(element => element.Equals(_holes[i].Node) || Holds(element, _holes[i].Node, 0, int.MaxValue)))
                {
                    _holes[i] = _holes[i] with { Message = null };
                    _followers.Add(_holes[i].Node.Node);
                }
        }

        private void UnpinnedNotesFollow(int start)
        {
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Message is { } message && _unpinnedVariants.TryGetValue(_holes[i].Node, out var note) && message == note)
                {
                    _holes[i] = _holes[i] with { Message = null };
                    _followers.Add(_holes[i].Node.Node);
                }
        }

        private void Retract(int start, int end)
        {
            for (var i = end - 1; i >= start; i--)
            {
                _holeNodes.Remove(_holes[i].Node.Node);
                _declarationHoles.Remove(_holes[i].Node);
                _moreSiblingRefusals.Remove(_holes[i].Node);
                _evidenceRefusals.Remove(_holes[i].Node);
                _holes.RemoveAt(i);
            }
        }

        private readonly HashSet<SyntaxNode> _followers = new(SyntaxByReference.Instance);

        private readonly Dictionary<SyntaxView, string> _payloadSlots = new();

        private HashSet<SyntaxView>? _writtenMapReceivers;

        private bool Follows(SyntaxView node) => _typed.HasSiblingRefusalBelow(node, _analysis) || (_typed.SymbolOf(node) switch
        {
            Symbol.Let let => (let.Statement.Value is { } letVal && _holeNodes.Contains(letVal.Node)) || _holeNodes.Contains(let.Statement.Node),
            Symbol.ArmBinder binder => _holeNodes.Contains(binder.Binder) || _followers.Contains(binder.Binder),
            Symbol.LambdaParam parameter => _holeNodes.Contains(parameter.Lambda.Node),
            Symbol.Parameter { Name: var name } => _current is { } site
                && site.Types.TryGetValue(name, out var declared) && _analysis.BindType(declared) is null,
            // A transition's field (#744) the same way: its declared type.
            Symbol.Field { Name: var field } => _current is { } fieldSite
                && fieldSite.Types.TryGetValue(field, out var fieldType) && _analysis.BindType(fieldType) is null,
            _ => false,
        });

        private bool JoinRefusedAtItsInstance(SyntaxView node, bool beside = false)
        {
            if (!ResultFlow.Branches(node) || typer._reach.Nested.Contains(Unwrap(node))) return false;
            return JoinTypes(BranchResults(node), _typed.TypeOf, _typed, _analysis) is { } joined
                && joined.All(part => part.Value is not null || beside && Empty(part.Key)) && Agreed(joined) is null
                && Unread(node);
        }

        private bool HoldsAnOwnJoinRefusal(SyntaxView node) => _ownJoinRefusals.Contains(Unwrap(node)) || Unwrap(node) switch
        {
            SomeExpressionSyntax { Value: { } val } => HoldsAnOwnJoinRefusal(val),
            ListExpressionSyntax list => list.Elements.Any(HoldsAnOwnJoinRefusal),
            VerifyFactSequenceSyntax seq => seq.Elements.Any(HoldsAnOwnJoinRefusal),
            ConstructExpressionSyntax map when OpenMap(map) => map.Assignments.Any(entry => entry.Value is not null && HoldsAnOwnJoinRefusal(entry.Value)),
            _ => false,
        };

        private bool JoinsAsItsControl(ConstructExpressionSyntax construct, int start, Func<FieldAssignmentSyntax, BoundType?>? declared = null)
        {
            var recorded = new List<SyntaxView>();
            foreach (var assignment in construct.Assignments)
                if (assignment.Value is { } val && JoinRefusedAtItsInstance(val, beside: true))
                {
                    _ownJoinRefusals.Add(Unwrap(val));
                    recorded.Add(Unwrap(val));
                }
            if (!construct.Assignments.Any(assignment => assignment.Value is not null && HoldsAnOwnJoinRefusal(assignment.Value))) return false;
            if (!construct.Assignments.Any(assignment => assignment.Value is { } val && (Typeless(val)
                    || declared?.Invoke(assignment) is { } type && recorded.Contains(Unwrap(val)) && !Fits(val, type))))
                return true;
            _ownJoinRefusals.ExceptWith(recorded);
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Message is not null && Follows(_holes[i].Node) && JoinRefusedAtItsInstance(_holes[i].Node))
                    _followers.Add((_holes[i] = _holes[i] with { Message = null }).Node.Node);
            return false;
        }

        private bool Typeless(SyntaxView value) => !HoldsAnOwnJoinRefusal(value) && _typed.RefusedInstance(value) is null
            && ((_typed.TypeOf(value) is not { } type || MentionsAParameter(type)) && _typed.HasSiblingRefusalBelow(value, _analysis)
                || SyntaxWalk.Children(value).Any(Typeless));

        private bool Fits(SyntaxView value, BoundType declared)
        {
            var container = _analysis.ResolveBaseType(declared)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } && name is "List" or "Option" or "Map" ? name : null;
            bool Each(SyntaxView result) => ResultFlow.Branches(Unwrap(result)) ? BranchResults(result).All(Each)
                : container is null || _typed.TypeOf(result) is { } type
                    && _analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var held } } && held == container;
            return Each(value);
        }

        private BoundType? FieldEvidence(SyntaxView value, BoundType declared, bool asControl, bool shape = false) =>
            !asControl ? _typed.TypeOf(value) ?? (_instancesAsBefore.TryGetValue(Unwrap(value), out var before) ? before : null)
                : HoldsAnOwnJoinRefusal(value) ? (shape && ResultFlow.Branches(Unwrap(value)) && Fits(value, declared) ? declared : null)
                : _typed.TypeOf(value) ?? (_typed.RefusedInstance(value) is var (_, first) && !MentionsAParameter(first) ? first : null);

        private readonly Dictionary<SyntaxView, BoundType> _instancesAsBefore = new();

        private BoundType? InstanceAsBefore(ConstructExpressionSyntax construct, IReadOnlyList<VariantField>? fields,
            (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner) generic)
        {
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            foreach (var assignment in construct.Assignments)
                if (assignment.Path.Count == 1 && assignment.Value is { } val
                    && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } fieldType
                    && (_typed.TypeOf(val) ?? (_instancesAsBefore.TryGetValue(Unwrap(val), out var held) ? held : null)) is { } value)
                    ModuleAnalysis.BindTypeParameters(fieldType, value, generic.Module, generic.Name, bindings);
            return generic.Parameters.All(parameter => bindings.TryGetValue(parameter, out var types) && types is [var type] && !MentionsAParameter(type))
                ? _analysis.Relocate(generic.Owner with { TypeArguments = [.. generic.Parameters.Select(parameter => bindings[parameter][0])] }, construct.Location)
                : null;
        }

        private void UnpinnedAsItsControl(ConstructExpressionSyntax construct, int start, bool asControl, Func<string> note)
        {
            if (!asControl) return;
            _unpinnedVariants[construct] = note();
            _ownJoinRefusals.Add(construct);
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Code != DiagnosticCodes.DistinctAliasMixing && !_slotRefusals.Contains(_holes[i].Node))
                    _followers.Add((_holes[i] = _holes[i] with { Message = null }).Node.Node);
        }

        private bool Unread(SyntaxView merge)
        {
            if (typer._reach.Received.Contains(Unwrap(merge))) return false;
            if (typer._readsKnown) return !_typed.IsReadMerge(merge);
            if (!typer._reach.Named.Contains(Unwrap(merge))) return true;
            DeferredUnread = true;
            return false;
        }

        private static readonly HashSet<SyntaxView> EmptyViews = [];

        internal static (HashSet<SyntaxView> Named, HashSet<SyntaxView> Received, HashSet<SyntaxView> Nested) Reach(SyntaxView root)
        {
            if (root is LiteralExpressionSyntax or NameExpressionSyntax or QualifiedNameExpressionSyntax or NoneExpressionSyntax)
                return (EmptyViews, EmptyViews, EmptyViews);
            HashSet<string>? names = null;
            List<LetStatementSyntax>? lets = null;
            HashSet<SyntaxView>? received = null;
            HashSet<SyntaxView>? nested = null;
            HashSet<SyntaxView>? methods = null;
            HashSet<SyntaxView>? results = null;
            HashSet<SyntaxView>? fields = null;
            void Visit(SyntaxView node, bool off, bool held, bool inField, bool inResult)
            {
                if (node is NameExpressionSyntax { Name: { } name }) (names ??= new(StringComparer.Ordinal)).Add(name);
                if (node is LetStatementSyntax let) (lets ??= []).Add(let);
                if (node is CallExpressionSyntax { Target: { } target }) (methods ??= []).Add(target);
                if (node is ConstructExpressionSyntax construct && !OpenMap(construct))
                {
                    foreach (var field in construct.Assignments)
                        if (field.Value is { } fv) (fields ??= []).Add(fv);
                }
                if (fields is not null && fields.Contains(node)) inField = true;
                var inRes = results is not null && results.Contains(node);
                if (inRes) inResult = true;
                if (inRes && received is not null && received.Contains(node)) held = true;
                if (off || held) (received ??= []).Add(node);
                if (inField && inResult) (nested ??= []).Add(node);
                if (node is TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax)
                    foreach (var result in BranchResults(node))
                    {
                        if (result is BlockSyntax) continue;
                        var unwrapped = Unwrap(result);
                        (results ??= []).Add(unwrapped);
                        if (off || held) (received ??= []).Add(unwrapped);
                    }
                foreach (var child in SyntaxWalk.Children(node))
                    Visit(child, node is MemberAccessExpressionSyntax { Object: { } obj } access && child.Equals(obj) && (methods is null || !methods.Contains(access)), node switch
                    {
                        ConstructExpressionSyntax => off || held,
                        FieldAssignmentSyntax field => held && field.Value?.Equals(child) == true,
                        ListExpressionSyntax or VerifyFactSequenceSyntax or SomeExpressionSyntax => held,
                        _ => false,
                    }, inField, inResult);
            }
            Visit(root, false, false, false, false);
            HashSet<SyntaxView> named = EmptyViews;
            if (lets is not null && names is not null)
            {
                HashSet<SyntaxView>? collected = null;
                foreach (var let in lets)
                    if (let.Name is not null && names.Contains(let.Name) && let.Value is not null)
                        foreach (var merge in ReadMerges(let.Value))
                            (collected ??= []).Add(merge);
                if (collected is not null) named = collected;
            }
            return (named, received ?? EmptyViews, nested ?? EmptyViews);
        }

        public bool DeferredUnread { get; private set; }

        private bool NamesAType(SyntaxView node) =>
            node is NameExpressionSyntax { Name: { } name }
            && _typed.SymbolOf(node) switch
            {
                Symbol.BuiltIn => true,
                Symbol.Declaration declaration => typer.FunctionNamed(declaration.Module, declaration.Name) is null,
                _ => false,
            }
            && _analysis.BindTypeNamed(name, node.Location) is not null;

        private static bool ReadsAnOldSpelling(SyntaxView node) => node switch
        {
            QualifiedNameExpressionSyntax path => path.Parts.Skip(1).Any(part => MemberSpellings.CurrentOf(part) is not null),
            MemberAccessExpressionSyntax { MemberName: { } member } => MemberSpellings.CurrentOf(member) is not null,
            _ => false,
        };

        public IEnumerable<(SyntaxView Node, bool Cascade)> Holes() =>
            _holes.Select(hole => (hole.Node, hole.Message is null || !IsRefusedCallback(hole.Node) && CausedBeneath(hole.Node)));

        public IEnumerable<(SyntaxView Node, string Message, string Code, bool BranchJoin, SourceLocation? At)> Causes()
        {
            foreach (var (node, message, code, branchJoin, at) in _holes)
            {
                // A map a read gives its type has no join (§3.3.1).
                if (message is null || !IsRefusedCallback(node) && CausedBeneath(node) || _mapJoins.Contains(node) && _typed.IsReadMerge(node)) continue;
                yield return (node, message, code, branchJoin, at);
                if (code == DiagnosticCodes.DistinctAliasMixing && _moreSiblingRefusals.TryGetValue(node, out var more))
                    foreach (var other in more)
                        yield return (node, other, code, false, at);
            }
        }

        public bool RefusesAsAnotherDeclaration(SyntaxView node) => _declarationHoles.Contains(node);

        public bool IsItsOwnCause(SyntaxView node) => _ownCauses.Contains(node) || _evidenceRefusals.Contains(node);

        private readonly HashSet<SyntaxView> _evidenceRefusals = [];

        private readonly HashSet<SyntaxView> _ownCauses = [];

        private readonly HashSet<SyntaxView> _declarationHoles = [];

        private void DeclarationHole(SyntaxView node, (string Code, string Message) refusal)
        {
            if (_holeNodes.Contains(node.Node)) return;
            Hole(node, refusal.Message, refusal.Code);
            _declarationHoles.Add(node);
        }

        private void RetractDeclarationHolesHeldBy(SyntaxView holder)
        {
            foreach (var node in _declarationHoles.Where(node => Holds(holder, node, 0)).ToList())
            {
                _holes.RemoveAll(hole => hole.Node.Equals(node));
                _holeNodes.Remove(node.Node);
                _declarationHoles.Remove(node);
            }
        }

        private bool UnpinnedBeneath(SyntaxView node) =>
            _unpinnedVariants.ContainsKey(node) || SyntaxWalk.Children(node).Any(UnpinnedBeneath);

        private bool HoleBeneath(SyntaxView node) =>
            _holeNodes.Contains(node.Node) || SyntaxWalk.Children(node).Any(HoleBeneath);

        private bool CausedBeneath(SyntaxView node) =>
            _mergeRefusals.Contains(node) ? SlotParts(Unwrap(node)).Any(ReportedInASlotPart)
            : SyntaxWalk.Children(node).Any(_mapJoins.Contains(node) || _ownJoinRefusals.Contains(node) ? JoinCauseBeneath : HoleBeneath);

        /// <summary>The parts whose merge is refused for a sibling alias. The refusal withdraws the refusals of the slots
        /// beneath it, so a hole there that reports nothing does not explain it.</summary>
        private readonly HashSet<SyntaxView> _mergeRefusals = [];

        private bool ReportedBeneath(SyntaxView node) => Reports(node) || SyntaxWalk.Children(node).Any(ReportedBeneath);

        /// <summary><see cref="ReportedBeneath"/> without the fields whose type the declaration fixes: they give a merge no type.</summary>
        private bool ReportedInASlotPart(SyntaxView node) =>
            Reports(node) || (SlotParts(Unwrap(node)).ToList() is { Count: > 0 } parts
                ? parts.Any(ReportedInASlotPart) : SyntaxWalk.Children(node).Any(ReportedBeneath));

        private bool Reports(SyntaxView node) =>
            _holes.Exists(hole => hole.Node.Equals(node) && hole.Message is not null) && !CausedBeneath(node);

        private readonly HashSet<SyntaxView> _letValues = [];

        private readonly HashSet<SyntaxView> _ownJoinRefusals = [];

        private bool JoinFailsBelow(SyntaxView node) =>
            node is ListExpressionSyntax { Elements.Count: > 1 } list && _typed.TypeOf(list) is null
                && list.Elements.All(element => _typed.TypeOf(element) is not null)
            || node is VerifyFactSequenceSyntax { Elements.Count: > 1 } seq && _typed.TypeOf(seq) is null
                && seq.Elements.All(element => _typed.TypeOf(element) is not null)
            || node is TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax && _typed.JoinAt(node) is { Agrees: false, Unknown: false }
            || _mapJoins.Contains(node)
            || SyntaxWalk.Children(node).Any(JoinFailsBelow);

        private bool JoinCauseBeneath(SyntaxView node) =>
            _holes.Exists(hole => hole.Node.Equals(node) && hole.Message is not null
                && !_slotRefusals.Contains(node) && hole.Code != DiagnosticCodes.DistinctAliasMixing)
            || SyntaxWalk.Children(node).Any(JoinCauseBeneath);

        public void Root(SyntaxView node, ImmutableDictionary<string, Symbol> env)
        {
            switch (node)
            {
                case BlockSyntax:
                    Statement(node, ref env, returnSlot);
                    return;
                case LetStatementSyntax or ReturnStatementSyntax or RejectStatementSyntax or EmitStatementSyntax
                    or IfStatementSyntax or ExpressionStatementSyntax:
                    Statement(node, ref env, null);
                    return;
                case FieldAssignmentSyntax field when typer._typed.TryGetFieldOwner(field, out var owner):
                    Assignment(field, env, owner);
                    return;
                case FieldExpectationSyntax expectation when typer._typed.TryGetFieldOwner(expectation.Node, out var owner):
                    ExpectationAssignment(expectation, env, owner);
                    return;
                case FieldAssignmentSyntax or IndexedFieldAssignmentSyntax or FieldExpectationSyntax:
                    foreach (var child in SyntaxWalk.Children(node))
                        Value(child, env, null);
                    return;
                default:
                    Value(node, env, null);
                    return;
            }
        }

        private void ScopeLet(LetStatementSyntax let, SyntaxView? next)
        {
            // A `let` has no site of its own; its value stands in the scope after the one before.
            if (next is LetStatementSyntax following) next = following.Value;
            if (next is null || let.Name is not { } letName || let.Value is not { } letValue
                || let.TypeAnnotation is not null && !let.Equals(typer._unannotated)
                || sites.FindSyntactic(next) is not { } before)
                return;
            var syntactic = SiteIndex.ScopeTypeOf(before, letName);
            // A value that reads a retyped `let` reads it at its type.
            var reread = ReadsARetypedLet(letValue);
            if (reread && sites.Reinferred(let) is { } again) syntactic = again;
            var recorded = _typed.TypeOf(let);
            var refused = HoldsARefusedConstruction(letValue, throughMaps: false);
            var inAMap = !refused && HoldsARefusedConstruction(letValue);
            if (syntactic is null
                    ? pins.ContainsKey(let) || !(ResultFlow.Branches(letValue) || letValue is ListExpressionSyntax)
                      || !refused && (recorded is not { TypeArguments.Count: > 0 } || UnfinishedWithin(recorded))
                    : syntactic.Bind(_analysis) is not { } bound || !UnfinishedWithin(bound))
            {
                if (reread && !(sites.Lets.TryGetValue((let.Location, letName), out var earlier) && sites.SameScopeType(earlier, syntactic)))
                    sites.Retype(let, syntactic);
                return;
            }
            // A value the pass leaves without a type for a name it reads has none either.
            var type = _untyped.Contains(letValue.Node) ? null
                // A `let` a use types keeps the scope its syntax reads (§3.3.1).
                : pins.ContainsKey(let) ? syntactic
                : refused ? (recorded is null ? syntactic
                    : typer._readRefused.Contains(let) && !UnfinishedWithin(recorded) ? ScopeType.Of(recorded) : null)
                : inAMap ? syntactic
                : recorded is not null && !UnfinishedWithin(recorded) ? ScopeType.Of(recorded)
                : UnpinnedBeneath(letValue) ? (IsBuiltInContainer(syntactic is not null ? syntactic.Bind(_analysis) : recorded)
                    && !ResultFlow.Leaves(letValue).Any(_unpinnedVariants.ContainsKey) ? Holder(let) : null)
                : syntactic;
            ScopeType? Holder(LetStatementSyntax holder)
            {
                _unpinnedHolders.Add(holder);
                return syntactic;
            }
            if (type is null)
            {
                _typeless.Add(let);
                _typed.RecordType(let, null);
                _typed.RecordRefusedPatternBinder(let);
                type = syntactic;
            }
            var current = sites.Lets.TryGetValue((let.Location, letName), out var scoped) ? scoped : syntactic;
            if (!sites.SameScopeType(current, type))
                sites.Retype(let, type);
        }

        private bool IsBuiltInContainer(BoundType? type) =>
            type is not null
            && HirReader.BuiltInBaseName(type, _analysis) is "List" or "Option" or "Map" or "Set" or "Result";

        private readonly HashSet<LetStatementSyntax> _typeless = [];

        private readonly HashSet<LetStatementSyntax> _unpinnedHolders = [];

        private readonly HashSet<SyntaxNode> _untyped = new(SyntaxByReference.Instance);

        private bool Untyped(SyntaxView node, BoundType? type) => _typeless.Count > 0 && _typed.SymbolOf(node) switch
        {
            Symbol.Let { Statement: var let } when node is NameExpressionSyntax => _typeless.Contains(let),
            Symbol.LambdaParam { Lambda: var lambda } when node is NameExpressionSyntax => _untyped.Contains(lambda.Node),
            Symbol.ArmBinder { Binder: var binder } when node is NameExpressionSyntax => _untyped.Contains(binder),
            _ => (type is null || UnfinishedWithin(type))
                && (SyntaxWalk.Children(node).Any(child => _untyped.Contains(child.Node))
                    || node is CallExpressionSyntax { Target: MemberAccessExpressionSyntax { Object: { } receiver } }
                       && _untyped.Contains(receiver.Node)),
        };

        public bool ReadRefusedLets(SyntaxView root)
        {
            if (_typeless.Count == 0) return false;
            var found = false;
            // A `let` over the name (`let c = q`) reads the holder too.
            LetStatementSyntax? Holder(SyntaxView name) => _typed.SymbolOf(name) is Symbol.Let { Statement: var let }
                ? let.Value is { } letVal && _typeless.Contains(let) && HoldsARefusedConstruction(letVal) ? let
                : let.Value is NameExpressionSyntax inner ? Holder(inner) : null
                : null;
            void Visit(SyntaxView node)
            {
                if (node is NameExpressionSyntax && Holder(node) is { } let
                    && _expectedAt.TryGetValue(node, out var slot) && !Unfinished(slot))
                    found |= typer._readRefused.Add(let);
                foreach (var child in SyntaxWalk.Children(node)) Visit(child);
            }
            Visit(root);
            return found;
        }

        private bool ReadsARetypedLet(SyntaxView node) =>
            node is NameExpressionSyntax && _typed.SymbolOf(node) is Symbol.Let { Statement: { Name: { } letName } let }
                && sites.Lets.ContainsKey((let.Location, letName))
            || SyntaxWalk.Children(node).Any(ReadsARetypedLet);

        private void Statement(SyntaxView node, ref ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            switch (node)
            {
                case BlockSyntax block:
                {
                    var inner = env;
                    for (var i = 0; i < block.Statements.Count; i++)
                    {
                        Statement(block.Statements[i], ref inner, null);
                        if (block.Statements[i] is LetStatementSyntax let)
                            ScopeLet(let, i + 1 < block.Statements.Count ? block.Statements[i + 1] : null);
                    }
                    return;
                }
                case LetStatementSyntax let:
                {
                    var written = let.Equals(typer._unannotated) ? null : let.TypeAnnotation;
                    var annotation = written is null ? null : _analysis.BindType(written);
                    if (written is not null)
                    {
                        _typed.RecordType(written, annotation);
                        if (annotation is null)
                            Hole(written, $"the type `{written.Name}` names nothing here");
                    }
                    var pin = annotation is null && pins.TryGetValue(let, out var pinned) ? pinned : null;
                    if (pin is not null) _typed.RecordPin(let, pin);
                    BoundType? value = null;
                    if (let.Value is { } letValue)
                    {
                        if (pin is not null) { Inherit(letValue); _pinnedValues++; }
                        if (pin is not null && HoldsARefusedConstruction(letValue)) _peerSlot[letValue] = null;
                        _letValues.Add(Unwrap(letValue));
                        try { value = ValueAt(annotation is not null, letValue, env, annotation ?? pin); }
                        finally { if (pin is not null) _pinnedValues--; }
                    }
                    _typed.RecordType(let, annotation ?? value ?? pin);
                    if (annotation is null && pin is null && let.Value is { } unannotatedValue
                        && (value is null || Unfinished(value)
                            || unannotatedValue is ConstructExpressionSyntax refusedMap && _ownJoinRefusals.Contains(refusedMap) && UnfinishedWithin(value))
                        && unannotatedValue is not ConstructExpressionSyntax { Bare: true } && !_untyped.Contains(unannotatedValue.Node))
                        _unfinishedLets.Add(let);
                    else if (annotation is null && pin is null && value is not null && let.Value is { } readValue
                        && ReadMerges(readValue).Any(merge => merge is not ListExpressionSyntax
                            || merge is ListExpressionSyntax { Elements.Count: > 1 } && UnfinishedWithin(value))
                        && HoldsARefusedConstruction(readValue))
                        _readMerges.Add(let);
                    if (let.Name is { } letName)
                    {
                        if (env.TryGetValue(letName, out var prior)
                            && prior is Symbol.Let or Symbol.Parameter or Symbol.LambdaParam or Symbol.ArmBinder or Symbol.ForallBinder)
                            _typed.RecordRebinding(let.Node, prior);
                        env = env.SetItem(letName, new Symbol.Let(letName, let));
                    }
                    return;
                }
                case ReturnStatementSyntax ret:
                    if (ret.Value is not { } retVal)
                        return;
                    if (returnSlot is null && _openLambdaReturns is { } open)
                        open.Add((retVal, env, HoleShaped(retVal) ? null : Value(retVal, env, null)));
                    else
                        Value(retVal, env, returnSlot);
                    return;
                case RejectStatementSyntax reject:
                {
                    if (reject.Error is not { } error) return;
                    if (ResultFlow.Branches(error) && typer._root is { } root
                        && typer._bodies.TryGetValue(root, out var function)
                        && ExternContracts.GetEffectiveRejects(function) is not null)
                        typer.BranchingRejection(error, function);
                    var namesAliasRejection = typer.NamesAliasRejection(error);
                    if (namesAliasRejection)
                        typer.Target(error);
                    if (RejectionForms.ResolveNamed(error) is not null)
                        for (SyntaxView? head = error; head is not null; head = (head as CallExpressionSyntax)?.Target)
                            _typed.RecordRejectionHead(head.Location);
                    var readsValue = error is NameExpressionSyntax { Name: { } valueName }
                        && TransitionRejections.IsValue(env.GetValueOrDefault(valueName), valueName)
                        || ReadsAField(error, env);
                    Value(error, env, readsValue ? null : typer.RejectSlot(error));
                    if (namesAliasRejection && _typed.TypeOf(error) is null)
                        OpaqueRejectionHead(error);
                    return;
                }
                case EmitStatementSyntax emit:
                    if (emit.Event is { } ev)
                        Value(ev, env, null);
                    return;
                case ExpressionStatementSyntax statement:
                    if (statement.Expression is { } expr)
                        Value(expr, env, expected);
                    return;
                case IfStatementSyntax conditional:
                {
                    if (conditional.Condition is { } cond)
                        Value(cond, env, Condition(cond, "an `if` condition"));
                    if (conditional.ThenBlock is { } thenBlock)
                    {
                        var then = env;
                        Statement(thenBlock, ref then, null);
                    }
                    if (conditional.ElseBlock is { } elseBlock)
                    {
                        var otherwise = env;
                        Statement(elseBlock, ref otherwise, null);
                    }
                    else if (conditional.ElseIf is { } elseIf)
                    {
                        var otherwise = env;
                        Statement(elseIf, ref otherwise, null);
                    }
                    return;
                }
                default:
                    Value(node, env, expected);
                    return;
            }
        }

        private BoundType? Value(SyntaxView node, ImmutableDictionary<string, Symbol> env, BoundType? expected,
            BoundType? constructedAlias = null, bool receiver = false)
        {
            if (_belowPeerSlot || !_inherited.Contains(node))
                return WalkValue(node, env, expected, constructedAlias, receiver);
            _belowPeerSlot = true;
            try { return WalkValue(node, env, expected, constructedAlias, receiver); }
            finally { _belowPeerSlot = false; }
        }

        /// <summary>The value at a slot that a declaration writes when <paramref name="written"/>.</summary>
        private BoundType? ValueAt(bool written, SyntaxView node, ImmutableDictionary<string, Symbol> env, BoundType? slot,
            BoundType? constructedAlias = null)
        {
            var below = _belowPeerSlot;
            _belowPeerSlot = below && !written;
            try { return Value(node, env, slot, constructedAlias); }
            finally { _belowPeerSlot = below; }
        }

        private bool WritesASlot(VariantField? field) =>
            field is not null && _analysis.BindType(field.Type) is { } declared && !MentionsTypeParameter(declared);

        private BoundType? WalkValue(SyntaxView node, ImmutableDictionary<string, Symbol> env, BoundType? expected,
            BoundType? constructedAlias, bool receiver)
        {
            if (node is ParenthesizedExpressionSyntax { Expression: { } innerExpr })
                return Value(innerExpr, env, expected, constructedAlias, receiver);
            if (node is ParenthesizedPatternSyntax { Pattern: { } innerPat })
                return Value(innerPat, env, expected, constructedAlias, receiver);
            if (node is BlockSyntax or LetStatementSyntax or ReturnStatementSyntax or RejectStatementSyntax
                or EmitStatementSyntax or IfStatementSyntax or ExpressionStatementSyntax)
            {
                var inner = env;
                Statement(node, ref inner, expected);
                return null;
            }
            if (node is BinaryExpressionSyntax { Left: BinaryExpressionSyntax, Operator: not ("==" or "!=") } binaryChain
                && !typer._opaqueRejections.Contains(binaryChain)
                && !typer._expectedRejections.Contains(binaryChain))
                return WalkLeftBinaryChain(binaryChain, env, expected, constructedAlias, receiver);

            if (expected is null && typer._rootSlots.TryGetValue(node, out var rootSlot))
                expected = rootSlot;
            if (_pinnedValues > 0 && _peerSlot.TryGetValue(node, out var peerSlot))
            {
                GivePeerSlots(node, peerSlot);
                if (expected is not null && typer._contextFreeMerges.Contains(node) && GenericFields(node) is not null)
                    expected = peerSlot;
            }
            var branching = ResultFlow.Branches(node);
            var conditionSlot = ConditionResultSlot(node, branching, expected);
            if (_writtenMapReceivers?.Contains(node) == true)
            {
                expected = null;
                _expectedAt.Remove(node);
                _typed.RecordConversion(node, Conversion.None.Instance);
                _typed.ForgetMisfit(node);
            }
            // A branch walked again at a slot no longer joins its results.
            if (node is TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax)
                _typed.ForgetJoin(node);
            if (typer._rowSlots.Contains(node))
                foreach (var part in node switch
                         {
                             SomeExpressionSyntax { Value: { } val } => [val],
                             ListExpressionSyntax list => list.Elements,
                             VerifyFactSequenceSyntax seq => seq.Elements,
                             _ => (IEnumerable<SyntaxView>)[],
                         })
                    typer._rowSlots.Add(part);
            if (typer._opaqueRejections.Contains(node) && !ReadsAField(node, env)
                && !ReadsFunctionCheckValue(node, env)
                && !(typer._ownedRejectionLeaves.Contains(node) && ReadsLocalRejectionHead(node, env)))
            {
                OpaqueRejection(node, env);
                return _typed.TypeOf(node);
            }
            if (ExpectedRejection(node, env, expected))
                return _typed.TypeOf(node);
            var outer = _current;
            _current = sites.Find(node) ?? _current;
            if (expected is not null) _expectedAt[node] = expected;
            if (node is ListExpressionSyntax or ListPatternSyntax or VerifyFactSequenceSyntax) _typed.RecordListSlot(node, expected is not null);
            try
            {
                var named = true;
                Symbol.Variant? caseOverMember = null;
                if (node is ItExpressionSyntax && SubjectApplications.AppliedFunction(node, rowOwner) is { Name: { } appliedName })
                    _typed.RecordSymbol(node, new Symbol.Declaration(typer._module.Name, appliedName));
                if (node is NameExpressionSyntax or QualifiedNameExpressionSyntax or NamePatternSyntax or CasePatternSyntax)
                {
                    if (typer.Resolve(node, env, _current, expected) is { } symbol)
                    {
                        _typed.RecordSymbol(node, symbol);
                        if (node is NameExpressionSyntax { Name: { } read } && symbol is Symbol.Variant readCase
                            && env.TryGetValue(read, out var member) && member is Symbol.Field)
                            caseOverMember = readCase;
                        if (node is NameExpressionSyntax { Name: { } spelled }
                            && typer.SubjectMemberReading(spelled, symbol, expected) is { Variant: { } both, Fits: true })
                            Hole(node,
                                $"`{spelled}` has two readings here: the member `{spelled}` of the result, and the case "
                                + $"`{both.Owner.Name.Head}.{spelled}`; write `{both.Owner.Name.Head}.{spelled}` for the case",
                                DiagnosticCodes.SubjectMemberOrVariant);
                        if (node is QualifiedNameExpressionSyntax path && symbol is Symbol.Member)
                        {
                            PathPrefixes(path, env);
                            if (path.Parts.Count > 0 && env.TryGetValue(path.Parts[0], out var head))
                                _typed.RecordPathHead(path, head);
                        }
                    }
                    else
                        named = false;
                }
                BoundType? type;
                if (node is ConstructExpressionSyntax { Bare: true } bare)
                    type = BareConstruct(bare, env, expected);
                else if (node is ConstructExpressionSyntax open && OpenGeneric(open) is { } generic)
                {
                    if (expected is not null && SameDeclaration(generic.Owner, expected)
                        && expected.TypeArguments.Count == generic.Parameters.Count)
                    {
                        type = _analysis.Relocate(expected, open.Location);
                        Children(node, env, type, expected);
                    }
                    else
                        type = InstantiatedConstruct(open, generic, env, expected);
                }
                else if (node is ConstructExpressionSyntax brace && GenericBraceVariant(brace, expected) is { } braceVariant)
                    type = InstantiatedBraceVariant(brace, braceVariant, env, expected);
                else if (node is ConstructExpressionSyntax map && OpenMap(map))
                    type = InferredMap(map, env, expected);
                else
                {
                    if (_inherited.Contains(node) && _typed.RecordedTypeOf(node) is { } earlier && MentionsAParameter(earlier))
                        _typed.ForgetTransient(node);
                    type = node is ConstructExpressionSyntax ? Synthesize(node, expected) : null;
                    Children(node, env, type, expected);
                    if (branching
                        && (conditionSlot ?? (receiver ? expected : null)) is { } resultSlot
                        && !ResultsFitSlot(node, resultSlot, receiver && conditionSlot is null))
                    {
                        expected = null;
                        _expectedAt.Remove(node);
                    }
                    type ??= Synthesize(node, expected);
                    // A member spelled like a case the slot takes reads as that case, not as the member.
                    if (caseOverMember is not null)
                        type = _analysis.Relocate(caseOverMember.Owner, node.Location);
                    if (type is null && node is QualifiedNameExpressionSyntax guardedPath
                        && typer.ReadsThroughAGuard(guardedPath)
                        && _typed.SymbolOf(guardedPath) is Symbol.Member guardedMember)
                        type = SymbolType(guardedMember, node);
                    if (node is CallExpressionSyntax call && type is not null && GenericVariant(call) is { Owner.TypeArguments.Count: 0 } inferred)
                        RecheckPayload(call, inferred, type, env);
                }
                return FinishValue(node, env, expected, constructedAlias, receiver, conditionSlot, type, named, branching);
            }
            finally
            {
                _current = outer;
            }
        }

        // Flatten left-associative binary spines iteratively so deep sums do not exhaust the Windows Debug stack (#1619).
        private BoundType? WalkLeftBinaryChain(
            BinaryExpressionSyntax root, ImmutableDictionary<string, Symbol> env, BoundType? expected,
            BoundType? constructedAlias, bool receiver)
        {
            var savedRootOuter = _current;
            var frames = new Stack<(BinaryExpressionSyntax Node, BoundType? Expected, BoundType? ConstructedAlias, bool Receiver,
                BoundType? ConditionSlot, BoundSite? Outer, bool Logical, bool Comparison, bool RightTakes)>();
            try
            {
                SyntaxView current = root;
                var curExpected = expected;
                var curConstructedAlias = constructedAlias;
                var curReceiver = receiver;
                while (current is BinaryExpressionSyntax { Left: BinaryExpressionSyntax leftBin, Right: { } rightExpr } bin
                       && bin.Operator is not ("==" or "!=")
                       && !typer._opaqueRejections.Contains(bin)
                       && !typer._expectedRejections.Contains(bin))
                {
                    if (curExpected is null && typer._rootSlots.TryGetValue(bin, out var rootSlot))
                        curExpected = rootSlot;
                    if (_pinnedValues > 0 && _peerSlot.TryGetValue(bin, out var peerSlot))
                        GivePeerSlots(bin, peerSlot);
                    var conditionSlot = ConditionResultSlot(bin, branching: false, curExpected);
                    if (_writtenMapReceivers?.Contains(bin) == true)
                    {
                        curExpected = null;
                        _expectedAt.Remove(bin);
                        _typed.RecordConversion(bin, Conversion.None.Instance);
                        _typed.ForgetMisfit(bin);
                    }
                    var outer = _current;
                    _current = sites.Find(bin) ?? _current;
                    if (curExpected is not null) _expectedAt[bin] = curExpected;
                    if (_inherited.Contains(bin) && _typed.RecordedTypeOf(bin) is { } earlier && MentionsAParameter(earlier))
                        _typed.ForgetTransient(bin);

                    typer._rowSlots.Add(leftBin);
                    typer._rowSlots.Add(rightExpr);
                    typer._wantsPayload.Add(leftBin);
                    typer._wantsPayload.Add(rightExpr);
                    _typed.RecordOperand(leftBin);
                    _typed.RecordOperand(rightExpr);

                    var logical = bin.Operator is "&&" or "||";
                    var comparison = !logical && bin.Operator is "<" or "<=" or ">" or ">=";
                    if (comparison)
                        KeepsOptionBeside(leftBin, rightExpr);
                    var rightTakes = !logical && (HoleShaped(rightExpr)
                        || comparison && LiteralShaped(rightExpr) && NumericLiteralKind(rightExpr) is null
                            && !WholeNumberConstants.TryLiteral(rightExpr, out _));

                    frames.Push((bin, curExpected, curConstructedAlias, curReceiver, conditionSlot, outer, logical, comparison, rightTakes));
                    current = leftBin;
                    curExpected = logical ? Condition(leftBin, $"an operand of `{bin.Operator}`") : null;
                    curConstructedAlias = null;
                    curReceiver = false;
                }

                var left = Value(current, env, curExpected, curConstructedAlias, curReceiver);
                while (frames.Count > 0)
                {
                    var (bin, bExpected, bConstructedAlias, bReceiver, bConditionSlot, bOuter, logical, comparison, rightTakes) = frames.Pop();
                    var rightExpr = bin.Right!;
                    var rightExpected = logical
                        ? Condition(rightExpr, $"an operand of `{bin.Operator}`")
                        : rightTakes ? left : null;
                    Value(rightExpr, env, rightExpected);
                    if (comparison && bin.Left is { } leftExpr && SubjectPathOf(leftExpr, env) is { } path
                        && string.Equals(path, SubjectPathOf(rightExpr, env), StringComparison.Ordinal))
                        Hole(bin,
                            $"`{bin.Operator}` compares the member `{path}` of the result with itself, so the row "
                            + "holds or fails whatever the result is; compare it with a value",
                            DiagnosticCodes.SelfComparison);
                    var type = Synthesize(bin, bExpected);
                    left = FinishValue(bin, env, bExpected, bConstructedAlias, bReceiver, bConditionSlot, type, named: true, branching: false);
                    _current = bOuter;
                }
                return left;
            }
            finally
            {
                _current = savedRootOuter;
            }
        }

        private BoundType? FinishValue(
            SyntaxView node, ImmutableDictionary<string, Symbol> env, BoundType? expected,
            BoundType? constructedAlias, bool receiver, BoundType? conditionSlot,
            BoundType? type, bool named, bool branching)
        {
            if (conditionSlot is not null && !branching)
            {
                var source = OptionSource(node, type);
                var result = Narrowed(node, source, conditionSlot) ?? source;
                if (result is null || ConversionLattice.Between(result, conditionSlot, _analysis) is null)
                {
                    expected = null;
                    _expectedAt.Remove(node);
                }
            }
            if ((expected is null || _inherited.Contains(node)
                    || _pinnedValues > 0 && typer._contextFreeMerges.Contains(node))
                && RefuseSiblingMerge(node))
            {
                if (expected is null) typer._contextFreeMerges.Add(node);
                type = null;
            }
            else if (type is not null
                     && (_inherited.Contains(node) || _pinnedValues > 0 && typer._contextFreeMerges.Contains(node))
                     && RefuseInheritedEvidence(node))
                type = null;
            if (type is not null && expected is null && node is SomeExpressionSyntax or ListExpressionSyntax or VerifyFactSequenceSyntax && HoldsAnOwnJoinRefusal(node))
                type = null;
            if (node switch
                {
                    ListExpressionSyntax list => list.Elements,
                    VerifyFactSequenceSyntax seq => seq.Elements,
                    ConstructExpressionSyntax entries when OpenMap(entries) =>
                        entries.Assignments.Select(entry => entry.Value).OfType<SyntaxView>().ToList(),
                    _ => null,
                } is { } elements && elements.Any(element => _typed.HasSiblingRefusalBelow(element, _analysis)))
                UnpinnedNotesWithin(elements);
            if (expected is not null && _typed.LetReadBy(node) is { Value: { } pinnedMapVal } pinnedMap
                && _ownJoinRefusals.Contains(pinnedMapVal))
                type = _typed.TypeOf(pinnedMap);
            if (_typed.LetReadBy(node) is { Value: { } bindingVal } binding && _typed.TypeOf(binding) is null
                && _typed.HasSiblingRefusalBelow(bindingVal, _analysis))
                type = null;
            type = OptionSource(node, type);
            var payload = Narrowed(node, type, expected);
            _typed.RecordUnwrap(node, payload is not null);
            if (payload is not null)
            {
                typer._narrowedFrom[node] = type!;
                type = payload;
            }
            var foreign = type is not null && ForeignBareVariant(node, expected);
            if (foreign) type = null;
            if (node is QualifiedNameExpressionSyntax casePath && _typed.SymbolOf(casePath) is Symbol.Member
                && !ValueHead(casePath.Parts, env, _current)
                && !typer._rejectionTargets.Contains(node) && !typer._expectedRejections.Contains(node)
                && !typer._opaqueRejections.Contains(node)
                && typer.CaseMemberRefusal(casePath) is { } caseRefusal)
            {
                type = null;
                Hole(node, caseRefusal.Message);
                if (caseRefusal.Lacks is { } lacks)
                    _typed.RecordCaseMemberLack(casePath.Location, lacks);
            }
            if (Untyped(node, type))
            {
                _untyped.Add(node.Node);
                type = null;
            }
            if (receiver && type is not null && expected is not null)
            {
                if (ConversionLattice.Between(type, expected, _analysis) is null)
                {
                    if (ReceiverListFitsSlot(node, expected))
                        type = _analysis.Relocate(expected, node.Location);
                    else
                    {
                        expected = null;
                        _expectedAt.Remove(node);
                    }
                }
                else if (_typed.ResultsAt(node, expected, _analysis, expandListBuilders: true).Any(result =>
                             !result.Node.Equals(node) && !FitsSlot(result.Type, result.Slot)))
                    type = null;
            }
            _typed.RecordType(node, type);
            if (_typed.SymbolOf(node) is Symbol.Variant variant && !_callTargets.Contains(node)
                && !typer._expectedRejections.Contains(node))
            {
                if (PayloadOf(variant) is { } fields)
                    PayloadHole(node, fields);
                else if (_analysis.VariantDomainOf(variant.Owner, typer.InjectionScope)?.TypeCaseOf(variant.Name) is { } held)
                    Hole(node, $"`{SyntaxSpelling.Spell(node)}` is the case that holds a `{held.Format()}`, so it is no value on "
                        + $"its own: write a value of type `{held.Format()}`");
            }
            if (!named)
                Hole(node, typer._rejectionTargets.Contains(node) || typer.UnboundHeadArgument(node) || NamesALeftOutType(node)
                    ? null
                    : $"`{SyntaxSpelling.Spell(node)}` names nothing here");
            else if ((type is null || _mapJoins.Contains(node)) && _unpinnedVariants.TryGetValue(node, out var unpinned))
            {
                if (!typer._unpinnedRowValues.Contains(node))
                    Hole(node, typer._rejectionTargets.Contains(node) && !typer._unclosedHeads.Contains(node)
                        || typer._unpinnedRowValues.Contains(typer._root!) || _followers.Contains(node.Node)
                        || _untyped.Contains(node.Node) ? null : unpinned);
            }
            // A refused path's value has its slot as context only (BuildSlot).
            else if (typer._pathValues.Contains(node) && type is not null)
            {
            }
            else if (type is not null && expected is not null && AmbiguousCase(type, expected) is { } ambiguous)
                Hole(node, ambiguous, DiagnosticCodes.AmbiguousUnionCase);
            else if (type is not null && (constructedAlias ?? expected) is { } landing
                && SiblingSlotMisfit(type, landing, node, constructedAlias is not null) is { } sibling)
            {
                SlotHole(node, sibling);
                if (constructedAlias is not null) _typed.RecordMisfit(node, constructedAlias);
            }
            else if (type is not null && expected is not null && ScalarSlotMisfit(type, expected, node) is { } misfit)
                SlotHole(node, misfit);
            else if (type is not null && expected is not null && DeclaredSlotMisfit(type, expected, node) is { } declared)
            {
                DeclarationHole(node, declared);
                if (declared.Code is DiagnosticCodes.ScalarSlotTypeMismatch or DiagnosticCodes.DeclaredTypeMismatch) _slotRefusals.Add(node);
            }
            else if (type is not null && expected is not null && !_ownJoinRefusals.Contains(node)
                && PayloadSlotMisfit(type, expected, node) is { } payloadMisfit)
                SlotHole(node, payloadMisfit);
            else if (type is not null && expected is not null && ContainerSlotMisfit(type, expected, node) is { } containerMisfit)
                SlotHole(node, (DiagnosticCodes.ScalarSlotTypeMismatch, containerMisfit));
            else if (type is null)
            {
                if (foreign || _twoReadings.Contains(node) || _untyped.Contains(node.Node) || Follows(node) && !_ownJoinRefusals.Contains(node) || typer._rejectionTargets.Contains(node)
                    || typer._undefinedSlots.Contains(node) || ReadsAnUnimportedField(node)
                    || typer.UntypedBindingUse(node) || ReadsAnOldSpelling(node))
                    Hole(node, null);
                else if (NamesAType(node))
                    Hole(node, $"`{SyntaxSpelling.Spell(node)}` names a type, not a value");
                else if (node is TernaryExpressionSyntax)
                    Hole(node, "the branches of this `? :` conditional share no type", branchJoin: true);
                else if (node is MatchExpressionSyntax)
                    Hole(node, "the arms of this `match` share no type", branchJoin: true);
                else if (node is TableExpressionSyntax)
                    Hole(node, "the rows of this `match` share no type", branchJoin: true);
                else
                    Hole(node, $"the type of `{SyntaxSpelling.Spell(node)}` cannot be inferred here"
                        + (expected is null && node is ConstructExpressionSyntax { Type: { TypeArgs.Count: 0, Name: { } braceName } } brace
                            && braceName.IndexOf('.') < 0 ? HiddenCaseOwnerHint(brace) : null));
            }
            if (expected is not null && type is not null
                && ConversionLattice.Between(type, expected, _analysis) is { } conversion)
                _typed.RecordConversion(node, conversion, expected);
            else
            {
                _typed.RecordConversion(node, Conversion.None.Instance);
                if (expected is not null && type is not null && !typer._pathValues.Contains(node))
                    _typed.RecordMisfit(node, expected);
            }
            if (typer._conditions.TryGetValue(node, out var clause)) BooleanCondition(node, type, clause);
            if (node is BinaryExpressionSyntax { Operator: { } binOp, Left: { } binLeft, Right: { } binRight })
                OperandReads(binOp, binLeft, binRight);
            else if (node is BinaryPatternSyntax { Operator: { } patOp, Left: { } patLeft, Right: { } patRight })
                OperandReads(patOp, patLeft, patRight);
            else if (node is FieldComparisonExpectationSyntax { Operator: { } cmpOp, Right: { } cmpRight } cmp)
                OperandRead(cmpOp, cmpRight, EnclosingFieldType(cmp));
            if (typer._equalityComparisons.Contains(node) && Results([node], node) is not null)
                RetractDeclarationHolesHeldBy(node);
            return type;
        }

        private HashSet<SyntaxView>? _conditionResults;

        private BoundType? ConditionResultSlot(SyntaxView node, bool branching, BoundType? expected)
        {
            if (expected?.Identity is not BoundTypeIdentity.BuiltIn { Name: "Boolean" })
                return null;
            if (_conditionResults?.Contains(node) == true)
                return expected;
            if (branching && typer._conditions.TryGetValue(node, out var condition) && condition == "an `if` condition")
            {
                MarkConditionResults(node);
                return expected;
            }
            return null;
        }

        private void MarkConditionResults(SyntaxView node)
        {
            if (!(_conditionResults ??= []).Add(node)
                || ResultFlow.ResultChildren(node) is not { } results)
                return;
            foreach (var result in results)
                MarkConditionResults(result);
        }

        private bool ResultsFitSlot(SyntaxView branch, BoundType slot, bool receiver)
        {
            foreach (var leaf in ResultFlow.Leaves(branch))
                if (!FitsSlot(_typed.TypeOf(leaf), slot) && !(receiver && ReceiverListFitsSlot(leaf, slot)))
                    return false;
            return true;
        }

        private bool ReceiverListFitsSlot(SyntaxView node, BoundType slot) =>
            slot.Identity is BoundTypeIdentity.BuiltIn { Name: "List" }
            && ListBuilders.Leaves(node).Any()
            && _typed.ResultsAt(node, slot, _analysis, expandListBuilders: true)
                .All(result => FitsSlot(result.Type, result.Slot));

        private bool FitsSlot(BoundType? type, BoundType slot) =>
            type is not null && ConversionLattice.Between(type, slot, _analysis) is not null;

        private void KeepsOptionBeside(SyntaxView left, SyntaxView right)
        {
            foreach (var (read, other) in new[] { (left, right), (right, left) })
            {
                if (!typer._present.Contains(read.Node)) continue;
                if (other is NoneExpressionSyntax or NonePatternSyntax
                        or LiteralExpressionSyntax { LiteralKind: LiteralKind.None }
                        or LiteralPatternSyntax { LiteralKind: LiteralKind.None }
                        or SomeExpressionSyntax or SomePatternSyntax
                    || !typer._present.Contains(other.Node)
                       && Peek(other) is { } otherType && OwnOptionPayload(otherType) is not null)
                    typer._keepsOption.Add(read);
            }
        }

        private static IEnumerable<SyntaxView> WithinReceiver(SyntaxView node) =>
            SyntaxWalk.Children(node).SelectMany(WithinReceiver).Prepend(node);

        private BoundType? Peek(SyntaxView node) =>
            _current is { } site
                ? typer.Reader.Synthesize(node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                : null;

        private BoundType? Narrowed(SyntaxView node, BoundType? type, BoundType? expected)
        {
            if (node is not (NameExpressionSyntax or QualifiedNameExpressionSyntax or MemberAccessExpressionSyntax)
                || type is null
                || !typer._present.Contains(node.Node)
                || typer._keepsOption.Contains(node)
                || OwnOptionPayload(type) is not { } payload)
                return null;
            var wanted = expected is null
                ? typer._wantsPayload.Contains(node)
                : _analysis.ResolveBaseType(expected)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } };
            return wanted ? _analysis.Relocate(payload, node.Location) : null;
        }

        private BoundType? OptionSource(SyntaxView node, BoundType? type) =>
            type is not null && OwnOptionPayload(type) is null
                && typer._narrowedFrom.TryGetValue(node, out var source) ? source : type;

        private BoundType? OwnOptionPayload(BoundType type) =>
            _analysis.ResolveBaseType(type) is
                { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } }
                ? payload
                : null;

        private void OperandReads(string op, SyntaxView left, SyntaxView right)
        {
            if (op is "==" or "!=" or "&&" or "||") return;
            OperandRead(op, left, _typed.TypeOf(right));
            OperandRead(op, right, _typed.TypeOf(left));
        }

        private void OperandRead(string op, SyntaxView operand, BoundType? otherType)
        {
            if (op is "==" or "!=" or "&&" or "||") return;
            var ordering = op is "<" or "<=" or ">" or ">=";
            if (_typed.TypeOf(operand) is not { } type
                || _typed.SlotAt(operand) is not null
                || _analysis.ResolveBaseType(type) is not
                    { AliasHops: > 0, Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar })
                return;
            if (ordering && otherType is not null && ModuleAnalysis.SameType(type, otherType))
                return;
            if (ConversionLattice.Between(type, scalar, _analysis) is { } read)
                _typed.RecordConversion(operand, read, scalar);
        }

        private (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner)? OpenGeneric(
            ConstructExpressionSyntax construct)
        {
            if (construct.Type is not { TypeArgs.Count: 0 } type
                || construct.Assignments.Count > 0 && construct.Assignments[0].IsMapEntry
                || _analysis.ConstructType(type) is not { } owner
                || _analysis.DeclarationOf(owner) is not { Arity: > 0 } declaration)
            {
                return null;
            }
            return declaration.Declaration switch
            {
                RecordDeclarationSyntax { Name: { } name } record => (declaration.Module.Name, name, record.TypeParams, owner),
                _ => null,
            };
        }

        private BoundType? BareConstruct(ConstructExpressionSyntax construct, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (expected is not null && _analysis.DeclarationOf(expected) is { Declaration: RecordDeclarationSyntax })
            {
                var built = _analysis.Relocate(expected, construct.Location);
                Children(construct, env, built, expected);
                return built;
            }
            Children(construct, env, null, expected);
            var written = construct.Assignments.Where(assignment => assignment.Path.Count > 0)
                .Select(assignment => assignment.Path[0]).Distinct(StringComparer.Ordinal).ToList();
            if (expected is not null && _analysis.DeclarationOf(expected) is { Declaration: UnionDeclarationSyntax { Name: { } unionName } }
                && _analysis.VariantDomainOf(expected, typer.InjectionScope) is { } domain)
            {
                var cases = domain.EffectiveVariants
                    .Where(variant => written.All(field => variant.Fields.Any(declared => declared.Name == field)))
                    .Select(variant => variant.Name).ToList();
                _unpinnedVariants[construct] =
                    $"`{{ … }}` at a slot of the union `{unionName}` must name its case: write "
                    + (cases.Count == 1 ? $"`{cases[0]} {{ … }}`" : "the case before the brace, `Case { … }`");
                return null;
            }
            var shapes = _analysis.ShapesDeclaring(written);
            _unpinnedVariants[construct] =
                (expected is null
                    ? "nothing here states the type that `{ … }` builds"
                    : $"`{{ … }}` builds a shape or an entity, and this slot is `{expected.Name.Format()}`")
                + ": write "
                + (shapes.Count == 1 ? $"`{shapes[0]} {{ … }}`" : "the type before the brace, `Name { … }`");
            return null;
        }

        private BoundType? InstantiatedConstruct(
            ConstructExpressionSyntax construct,
            (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner) generic,
            ImmutableDictionary<string, Symbol> env,
            BoundType? expected)
        {
            var start = _holes.Count;
            var fields = construct.Type is { } constructType ? _analysis.ConstructFields(constructType) : null;
            foreach (var value in ParameterisedFields(construct.Assignments, fields)) { Inherit(value); _givenByPeers.Add(value); }
            Children(construct, env, null, expected);
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            var refused = false;
            var asControl = JoinsAsItsControl(construct, start, assignment => assignment.Path.Count == 1
                && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field ? _analysis.BindType(field.Type) : null);
            foreach (var assignment in construct.Assignments)
            {
                if (assignment.Path.Count == 1 && assignment.Value is { } val
                    && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } fieldType
                    && FieldEvidence(val, fieldType, asControl, shape: true) is { } value
                    && !BindEvidence(fieldType, value, generic.Module, generic.Name, bindings, val))
                    refused = true;
            }
            if (refused)
            {
                typer._contextFreeMerges.Add(construct);
                var partial = AgreeingInstance(generic.Owner, generic.Module, generic.Name, generic.Parameters, bindings);
                _typed.RecordRefusedInstance(construct, partial,
                    _analysis.Relocate(FirstEvidenceInstance(partial, generic.Parameters, bindings), construct.Location));
                bool Agrees(FieldAssignmentSyntax assignment) => assignment.Path.Count == 1
                    && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared)
                    && _analysis.MemberTypeOf(partial, assignment.Path[0]) is { } slot && !MentionsTypeParameter(slot);
                RefusedConstructions[construct] = [.. ParameterisedFields(construct.Assignments.Where(assignment => !Agrees(assignment)), fields)];
                RetractHolesWithin(start, construct.Assignments.Where(Agrees).Select(assignment => assignment.Value).OfType<SyntaxView>().ToList());
                Construct(construct, env, partial, Agrees);
                return null;
            }
            var siblingRefusal = construct.Assignments.Any(assignment => assignment.Value is not null
                && _typed.HasSiblingRefusalBelow(assignment.Value, _analysis));
            foreach (var parameter in bindings.Where(binding => siblingRefusal ? MentionsAParameter(binding.Value[0]) : UnfinishedWithin(binding.Value[0]))
                         .Select(binding => binding.Key).ToList())
                bindings.Remove(parameter);
            var declaredFields = _analysis.DeclarationOf(generic.Owner)?.Declaration is RecordDeclarationSyntax record
                ? record.Fields
                : null;
            var typeName = construct.Type?.Name ?? generic.Name;
            string Unpinned() =>
                $"cannot infer {string.Join(" and ", Unfollowed(construct, declaredFields, [.. generic.Parameters.Where(parameter => !bindings.ContainsKey(parameter))]).Select(parameter => $"`{parameter}`"))} of `{generic.Name}` "
                + $"for `{typeName} {{ … }}`: nothing here pins it. "
                + $"Write `{typeName}<{string.Join(", ", generic.Parameters.Select(_ => "…"))}> {{ … }}`, "
                + "or use the value where a slot states its type";
            if (!generic.Parameters.All(bindings.ContainsKey) && siblingRefusal)
            {
                UnpinnedNotesFollow(start);
                if (asControl && InstanceAsBefore(construct, fields, generic) is { } before) _instancesAsBefore[construct] = before;
                UnpinnedAsItsControl(construct, start, asControl, Unpinned);
                return null;
            }
            var besideJoins = !generic.Parameters.All(bindings.ContainsKey)
                && construct.Assignments.Any(assignment => assignment.Value is not null && JoinFailsBelow(assignment.Value));
            for (var i = _holes.Count - 1; i >= start; i--)
            {
                if (besideJoins && _slotRefusals.Contains(_holes[i].Node)) continue;
                _followers.Add(_holes[i].Node.Node);
                Retract(i, i + 1);
            }
            if (generic.Parameters.All(bindings.ContainsKey))
            {
                var instance = _analysis.Relocate(
                    generic.Owner with { TypeArguments = [.. generic.Parameters.Select(parameter => bindings[parameter][0])] },
                    construct.Location);
                Children(construct, env, instance, expected);
                return instance;
            }
            UninferredConstructions[construct] = [.. ParameterisedFields(construct.Assignments, fields)];
            _unpinnedVariants[construct] = Unpinned();
            return null;
        }

        internal static bool OpenMap(ConstructExpressionSyntax construct) =>
            construct.Type is { Name: "Map", TypeArgs.Count: 0 }
            && construct.Assignments.All(assignment => assignment.IsMapEntry);

        private BoundType? InferredMap(ConstructExpressionSyntax map, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (expected is not null
                && _analysis.ResolveBaseType(expected)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 } slot)
            {
                var pinned = _analysis.Relocate(slot, map.Location);
                Children(map, env, pinned, expected);
                return pinned;
            }
            Children(map, env, null, expected);
            const string Remedy = "or use the map where a slot states its type";
            if (map.Assignments.Count == 0)
            {
                _unpinnedVariants[map] =
                    "cannot infer the key and value types of `Map { }`: nothing here pins them. "
                    + "Write `Map<…, …> { }`, " + Remedy;
                return null;
            }
            var keys = map.Assignments.Select(assignment => assignment.Key).OfType<SyntaxView>().ToList();
            var values = map.Assignments.Select(assignment => assignment.Value).OfType<SyntaxView>().ToList();
            var typeOf = JoinTypeOf(keys.Concat(values));
            BoundType? OwnType() =>
                keys.Concat(values).All(part => _typed.TypeOf(part) is not null)
                && Results(keys, map) is { } ownKey && Results(values, map) is { } ownValue
                    ? _analysis.BuiltInType("Map", [ownKey, ownValue], map.Location)
                    : null;
            var partOf = typeOf ?? _typed.TypeOf;
            if (keys.Concat(values).Any(part => partOf(part) is null))
                return null;
            var key = JoinedParts(keys, map, typeOf);
            var value = JoinedParts(values, map, typeOf);
            if (key is null || value is null)
            {
                var (what, parts) = key is null ? ("keys", keys) : ("values", values);
                var distinct = new List<BoundType>();
                foreach (var part in parts)
                    if (partOf(part) is { } partType && !distinct.Any(seen => ModuleAnalysis.SameType(seen, partType)))
                        distinct.Add(partType);
                _unpinnedVariants[map] =
                    $"the {what} of this map are {string.Join(" and ", distinct.Take(2).Select(type => $"`{type.Name.Format()}`"))}, "
                    + "which have no common type. Write `Map<…, …> { … }`, " + Remedy;
                _mapJoins.Add(map);
                if (typeOf is null) return null;
                // A member read off it gives it the type its parts have alone.
                if (typer._reach.Received.Contains(map)) return OwnType();
                _ownJoinRefusals.Add(map);
                return expected is null ? OwnType() : null;
            }
            if (typeOf is not null) return OwnType();
            var instance = _analysis.BuiltInType("Map", [key, value], map.Location);
            Children(map, env, instance, expected);
            return instance;
        }

        private List<string> Unfollowed(ConstructExpressionSyntax construct, IReadOnlyList<FieldDeclarationSyntax>? declared, List<string> missing)
        {
            var rest = missing.Where(parameter => !construct.Assignments.Any(assignment => assignment.Path.Count == 1
                && assignment.Value is { } val
                && (_untyped.Contains(val.Node)
                    || val is NameExpressionSyntax && _typed.SymbolOf(val) is Symbol.Let { Statement: var holder }
                       && _unpinnedHolders.Contains(holder))
                && declared?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { Type: { } fieldType }
                && Names(fieldType, parameter))).ToList();
            if (rest.Count > 0) return rest;
            _untyped.Add(construct.Node);
            return missing;
        }

        private List<string> Unfollowed(ConstructExpressionSyntax construct, IReadOnlyList<VariantField>? declared, List<string> missing)
        {
            var rest = missing.Where(parameter => !construct.Assignments.Any(assignment => assignment.Path.Count == 1
                && assignment.Value is { } val
                && (_untyped.Contains(val.Node)
                    || val is NameExpressionSyntax && _typed.SymbolOf(val) is Symbol.Let { Statement: var holder }
                       && _unpinnedHolders.Contains(holder))
                && declared?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                && Names(field.Type, parameter))).ToList();
            if (rest.Count > 0) return rest;
            _untyped.Add(construct.Node);
            return missing;
        }

        private static bool Names(TypeReferenceSyntax type, string parameter) =>
            type.Name == parameter || type.TypeArgs.Any(argument => Names(argument, parameter));

        private static bool Names(WrittenType type, string parameter) =>
            type.Head == parameter || type.Name.Arguments.Any(argument => NamesTypeName(argument, parameter));

        private static bool NamesTypeName(TypeName type, string parameter) =>
            type.Head == parameter || type.Arguments.Any(argument => NamesTypeName(argument, parameter));

        internal static bool MentionsAParameter(BoundType type) =>
            type.Identity is BoundTypeIdentity.TypeParameter || type.TypeArguments.Any(MentionsAParameter);

        private Symbol.Variant? GenericBraceVariant(ConstructExpressionSyntax construct, BoundType? expected)
        {
            if (construct.Type is not { TypeArgs.Count: 0, Name: { } name } type
                || construct.Assignments.Any(assignment => assignment.IsMapEntry)
                || _analysis.ConstructType(type) is not null)
                return null;
            var variant = name.IndexOf('.') >= 0
                ? ConstructedVariant(construct, expected) is { } owner
                    ? new Symbol.Variant(owner, name.Split('.')[^1])
                    : null
                : typer.VariantOf(name, expected) as Symbol.Variant;
            return variant is not null && _analysis.GenericUnionOf(variant.Owner) is not null ? variant : null;
        }

        private BoundType? InstantiatedBraceVariant(
            ConstructExpressionSyntax construct, Symbol.Variant variant, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var (module, union, parameters) = _analysis.GenericUnionOf(variant.Owner)!.Value;
            var owner = _analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner;
            var payload = _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant.Name);
            BoundType? instance = owner.TypeArguments.Count == parameters.Count ? owner
                : expected is not null && _analysis.ResolveBaseType(expected)?.Base is { } slot
                  && slot.Identity == owner.Identity && slot.TypeArguments.Count == parameters.Count
                    ? slot
                    : null;
            if (instance is null)
            {
                var start = _holes.Count;
                foreach (var value in ParameterisedFields(construct.Assignments, payload)) { Inherit(value); _givenByPeers.Add(value); }
                BraceVariantFields(construct, variant, env, payload, null);
                var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
                var refused = false;
                var asControl = JoinsAsItsControl(construct, start);
                foreach (var assignment in construct.Assignments)
                    if (assignment.Path.Count == 1 && assignment.Value is { } val
                        && payload?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                        && _analysis.BindType(field.Type) is { } fieldType
                        && FieldEvidence(val, fieldType, asControl) is { } value
                        && !BindEvidence(fieldType, value, module, union, bindings, val))
                        refused = true;
                if (refused)
                {
                    typer._contextFreeMerges.Add(construct);
                    var partial = AgreeingInstance(owner, module, union, parameters, bindings);
                    _typed.RecordRefusedInstance(construct, partial,
                        _analysis.Relocate(FirstEvidenceInstance(partial, parameters, bindings), construct.Location));
                    bool Agrees(FieldAssignmentSyntax assignment) => assignment.Path.Count == 1
                        && payload?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                        && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared)
                        && !MentionsTypeParameter(_analysis.Instantiated(declared, partial));
                    RefusedConstructions[construct] = [.. ParameterisedFields(construct.Assignments.Where(assignment => !Agrees(assignment)), payload)];
                    RetractHolesWithin(start, construct.Assignments.Where(Agrees).Select(assignment => assignment.Value).OfType<SyntaxView>().ToList());
                    BraceVariantFields(construct, variant, env, payload, partial, Agrees);
                    return null;
                }
                foreach (var parameter in bindings.Where(binding => MentionsAParameter(binding.Value[0])).Select(binding => binding.Key).ToList())
                    bindings.Remove(parameter);
                // As for a construction: a field's sibling refusal stands alone.
                if (!parameters.All(bindings.ContainsKey)
                    && construct.Assignments.Any(assignment => assignment.Value is not null && _typed.HasSiblingRefusalBelow(assignment.Value, _analysis)))
                {
                    UnpinnedNotesFollow(start);
                    UnpinnedAsItsControl(construct, start, asControl, Unpinned);
                    if (construct.Type is { } ct) _typed.RecordType(ct, null);
                    return null;
                }
                for (var i = start; i < _holes.Count; i++)
                    _followers.Add(_holes[i].Node.Node);
                Retract(start, _holes.Count);
                if (!parameters.All(bindings.ContainsKey))
                {
                    UninferredConstructions[construct] = [.. ParameterisedFields(construct.Assignments, payload)];
                    _unpinnedVariants[construct] = Unpinned();
                    if (construct.Type is { } ct) _typed.RecordType(ct, null);
                    return null;
                }
                string Unpinned() =>
                    $"cannot infer {string.Join(" and ", Unfollowed(construct, payload, [.. parameters.Where(parameter => !bindings.ContainsKey(parameter))]).Select(parameter => $"`{parameter}`"))} of `{union}` "
                    + $"for `{construct.Type?.Name} {{ … }}`: nothing here pins it. "
                    + "Use the value where a slot states its type, "
                    + $"such as a `let` written `: {union}<{string.Join(", ", parameters.Select(_ => "…"))}>`";
                instance = owner with { TypeArguments = [.. parameters.Select(parameter => bindings[parameter][0])] };
            }
            instance = _analysis.Relocate(instance, construct.Location);
            BraceVariantFields(construct, variant, env, payload, instance);
            return instance;
        }

        private void BraceVariantFields(
            ConstructExpressionSyntax construct, Symbol.Variant variant, ImmutableDictionary<string, Symbol> env,
            IReadOnlyList<VariantField>? payload, BoundType? instance,
            Func<FieldAssignmentSyntax, bool>? only = null)
        {
            if (only is null && construct.Type is { } ct) _typed.RecordType(ct, instance);
            var variantName = $"{(instance ?? variant.Owner).Name.Head}.{variant.Name}";
            foreach (var assignment in construct.Assignments.Where(only ?? (_ => true)))
            {
                if (assignment.Value is not { } val) continue;
                var field = assignment.Path.Count == 1
                    ? payload?.FirstOrDefault(declared => declared.Name == assignment.Path[0])
                    : null;
                var declared = field is null ? null : _analysis.BindType(field.Type);
                var slot = instance is null || declared is null ? declared : _analysis.Instantiated(declared, instance);
                if (slot is not null && MentionsTypeParameter(slot)) slot = null;
                if (slot is not null) _payloadSlots[val] = $"payload field '{field!.Name}' of variant '{variantName}'";
                ValueAt(WritesASlot(field), val, env, slot);
            }
        }

        private void RecheckPayload(CallExpressionSyntax call, Symbol.Variant variant, BoundType instance, ImmutableDictionary<string, Symbol> env)
        {
            if (instance.TypeArguments.Count == 0
                || _analysis.VariantDomainOf(instance, typer.InjectionScope)?.PayloadOf(variant.Name) is not { } payload)
                return;
            for (var i = 0; i < call.Arguments.Count && i < payload.Count; i++)
            {
                var argument = call.Arguments[i];
                if (_analysis.BindType(payload[i].Type) is not { } declared
                    || _analysis.Instantiated(declared, instance) is not { } slot
                    || MentionsTypeParameter(slot)
                    || _typed.TypeOf(argument) is not { } given
                    || ModuleAnalysis.SameType(given, slot))
                    continue;
                if (payload.Count > 1 && _typed.SlotAt(argument) is null
                    && LiteralShapes.IsIntegerLiteralSeed(argument)
                    && ConversionLattice.Between(given, slot, _analysis) is not null)
                    continue;
                _payloadSlots[argument] = $"payload field '{payload[i].Name}' of variant "
                    + $"'{instance.Name.Head}.{variant.Name}' at `{instance.Name.Format()}`, the instance its arguments pin";
                var declaredMisfit = DeclaredSlotMisfit(given, slot, argument);
                if ((declaredMisfit ?? PayloadSlotMisfit(given, slot, argument)) is { } refusal)
                {
                    _typed.RecordConversion(argument, Conversion.None.Instance);
                    _typed.RecordMisfit(argument, slot);
                    if (declaredMisfit is not null) DeclarationHole(argument, refusal);
                    else Hole(argument, refusal.Message, refusal.Code);
                    continue;
                }
                Value(argument, env, slot);
            }
        }

        private Symbol.Variant? GenericVariant(SyntaxView node) =>
            (node switch
            {
                NameExpressionSyntax or QualifiedNameExpressionSyntax => _typed.SymbolOf(node),
                CallExpressionSyntax { Target: (NameExpressionSyntax or QualifiedNameExpressionSyntax) and var target } => _typed.SymbolOf(target),
                _ => null,
            }) is Symbol.Variant variant && _analysis.GenericUnionOf(variant.Owner) is not null
                ? variant
                : null;

        private BoundType? InstantiatedVariant(SyntaxView node, Symbol.Variant variant, BoundType? expected)
        {
            var (module, union, parameters) = _analysis.GenericUnionOf(variant.Owner)!.Value;
            var owner = _analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner;
            if (owner.TypeArguments.Count == parameters.Count)
                return _analysis.Relocate(owner, node.Location);
            if (expected is not null && _analysis.ResolveBaseType(expected)?.Base is { } slot
                && slot.Identity == owner.Identity && slot.TypeArguments.Count == parameters.Count)
                return _analysis.Relocate(slot, node.Location);
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            if (node is CallExpressionSyntax call
                && _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant.Name) is { } fields)
            {
                var refused = false;
                for (var i = 0; i < call.Arguments.Count && i < fields.Count; i++)
                    if (_analysis.BindType(fields[i].Type) is { } field && _typed.TypeOf(call.Arguments[i]) is { } argument
                        && !BindEvidence(field, argument, module, union, bindings, call.Arguments[i]))
                        refused = true;
                if (refused)
                {
                    typer._contextFreeMerges.Add(node);
                    return null;
                }
            }
            if (parameters.All(bindings.ContainsKey))
                return _analysis.Relocate(
                    owner with { TypeArguments = [.. parameters.Select(parameter => bindings[parameter][0])] }, node.Location);
            if (node is CallExpressionSyntax { Arguments: var given } && given.Any(argument => _typed.HasSiblingRefusalBelow(argument, _analysis)))
                return null;
            var missing = parameters.Where(parameter => !bindings.ContainsKey(parameter)).ToList();
            var written = SyntaxSpelling.Spell(node is CallExpressionSyntax { Target: { } target } ? target : node);
            _unpinnedVariants[node] =
                $"cannot infer {string.Join(" and ", missing.Select(parameter => $"`{parameter}`"))} of `{union}` for `{written}`: "
                + $"nothing here pins it. Write `{union}<{string.Join(", ", parameters.Select(_ => "…"))}>.{variant.Name}`, "
                + "or use the value where a slot states its type";
            return null;
        }


        private static LiteralKind? NumericLiteralKind(SyntaxView node) => Unwrap(node) switch
        {
            LiteralExpressionSyntax { LiteralKind: (LiteralKind.Integer or LiteralKind.Decimal) and var kind } => kind,
            UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax { LiteralKind: (LiteralKind.Integer or LiteralKind.Decimal) and var kind } } => kind,
            LiteralPatternSyntax { LiteralKind: (LiteralKind.Integer or LiteralKind.Decimal) and var kind } => kind,
            UnaryPatternSyntax { FoldedSignedLiteral: { Kind: (LiteralKind.Integer or LiteralKind.Decimal) and var kind } } => kind,
            UnaryPatternSyntax { Operator: "-", Operand: LiteralPatternSyntax { LiteralKind: (LiteralKind.Integer or LiteralKind.Decimal) and var kind } } => kind,
            _ => null,
        };

        private BoundType? EnclosingFieldType(SyntaxView node)
        {
            if (FieldExpectationSyntax.ItemOf(node)?.Path is not { } path || typer._predicateSubjectType is not { } subject)
                return null;
            return ExpectedFieldType(subject, path, node.Location, _analysis);
        }

        private BoundType? Synthesize(SyntaxView node, BoundType? expected)
        {
            if (node is CallExpressionSyntax pinned && _genericRowInstances.TryGetValue(pinned, out var rowInstance))
                return _analysis.Relocate(rowInstance, pinned.Location);
            if (node is CallExpressionSyntax head && typer._transitionHeads.TryGetValue(head, out var transition))
                // A generic host is the instantiation its subject spells.
                return head.Arguments.Count > 0 && _typed.TypeOf(head.Arguments[0]) is { TypeArguments.Count: > 0 } instance
                       && transition.Owner is { } host && SameDeclaration(instance, host)
                    ? _analysis.Relocate(instance, head.Location)
                    : transition.Owner;
            if (node is CallExpressionSyntax fold && _foldAccumulators.TryGetValue(fold, out var accumulator))
                return accumulator;
            if (node is CallExpressionSyntax map && _selectorSlots.TryGetValue(map, out var mapped))
            {
                var element = mapped.Result;
                if (map.Arguments.OfType<LambdaExpressionSyntax>().FirstOrDefault() is { Body: { } mapperBody } mapper
                    && LambdaBodyType(mapper, mapperBody) is { } produced
                    && !_analysis.ValueFitsSlot(produced, element)
                    && !(ConversionLattice.ConvertsContents(produced, element, _analysis)
                        && ConversionLattice.StoredLands(produced, element, _analysis))
                    && !LiteralShaped(mapperBody))
                {
                    RecordMappedResults(mapperBody);
                    element = produced;
                }
                if (mapped.Grouped is { } grouped)
                    return _analysis.BuiltInType("Map", [element, grouped], map.Location);
                var list = _analysis.BuiltInType("List", [element], map.Location);
                return mapped.Kind == CollectionResultKind.Zipped ? _analysis.BuiltInType("Option", [list], map.Location) : list;
            }
            if (SubjectApplications.AppliedFunction(node, rowOwner) is { ReturnType: { } subjectReturn }
                && !(node is CallExpressionSyntax { Target: { } applied } && _typed.SubjectReadByName(applied) is not null))
                return _analysis.BindType(subjectReturn);
            if (node is LambdaExpressionSyntax { Body: { } lambdaBody } lambda)
                return LambdaParameterTypes(lambda) is { } parameters && LambdaBodyType(lambda, lambdaBody) is { } body
                    ? _analysis.BuiltInType("Func", [.. parameters, body], lambda.Location)
                    : null;
            if (node is NameExpressionSyntax && _typed.SymbolOf(node) is Symbol.LambdaParam { Lambda: var lambdaOf, Index: var indexOf }
                && _typed.TryGetLambdaParameter(lambdaOf, indexOf, out var parameterType) && parameterType is not null)
                return parameterType;
            if (NumericLiteralKind(node) is { } numberKind && expected is not null
                && _analysis.ResolveBaseType(expected)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var numeric } } numericType
                && HirReader.LiteralSpellsBase(numberKind, numeric))
                return _analysis.Relocate(numericType, node.Location);
            // A text literal at a slot whose base is a scalar it spells is that scalar, also when the text names no value
            // of it, which is the only mistake; an alias of the scalar is entered by the conversion at the slot.
            if (node is LiteralExpressionSyntax { LiteralKind: LiteralKind.String, RawValue: not null }
                    or LiteralPatternSyntax { LiteralKind: LiteralKind.String, RawValue: not null }
                && expected is not null
                && _analysis.ResolveBaseType(expected) is { Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var scalar } } scalarType } resolvedText
                && HirReader.LiteralSpellsBase(LiteralKind.String, scalar))
                return resolvedText.AliasHops == 0 ? expected : _analysis.Relocate(scalarType, node.Location);
            // A list literal at a `Bytes` slot is the byte string it builds.
            if (node is ListExpressionSyntax or ListPatternSyntax && expected is not null && IsBuiltIn(expected, "Bytes"))
                return expected;
            if (GenericVariant(node) is { } generic)
                return InstantiatedVariant(node, generic, expected);
            if (node is CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts.Count: 2 } colorColor }
                && _current is { } callSite && SiteIndex.ScopeTypeOf(callSite, colorColor.Parts[0]) is { } headType
                && ColorColorCalls.TwoReadings(colorColor, headType, _analysis) != ColorColorCalls.StaticMember.None)
            {
                _twoReadings.Add(node);
                return null;
            }
            if (InstantiatedBinding(node) is { } instantiated)
                return instantiated;
            if (node is CallExpressionSyntax { Target: NameExpressionSyntax built } && typer._targetCalls.ContainsKey(built)
                && _typed.SymbolOf(built) is Symbol.Variant state)
                return _analysis.Relocate(state.Owner, node.Location);
            if (node is NameExpressionSyntax { Name: { } rootName } && _typed.SymbolOf(node) is Symbol.Parameter
                && rootNames is not null && rootNames.TryGetValue(rootName, out var rootType) && rootType is not null)
                return rootType;
            if (node is NameExpressionSyntax && _typed.SymbolOf(node) is Symbol.ArmBinder { Binder: var armBinder }
                && _typed.TypeOf(armBinder) is { } armType)
                return armType;
            // The arms already enter the alias. Their unconverted common type would add a second landing at the join.
            if (node is TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax
                && expected is not null && _analysis.ResolveBaseType(expected) is { AliasHops: > 0 }
                && ResultFlow.Leaves(node).All(leaf => _typed.SlotAt(leaf) is { } slot && ModuleAnalysis.SameType(slot, expected)))
                return expected;
            if ((node is TableExpressionSyntax || node is MatchExpressionSyntax or TernaryExpressionSyntax && !Statements(node)) && expected is null
                && JoinTypeOf(ResultFlow.Leaves(node)) is not null)
                return ResultJoin(node);
            if (_current is { } site
                && typer.Reader.Synthesize(
                    node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders) is { } bound)
                return bound;
            if (_current is null
                && typer.Reader.Synthesize(
                    node, EmptyScope, EmptyTypes, null, _analysis) is { } rootless)
                return rootless;
            return node switch
            {
                FieldComparisonExpectationSyntax => _analysis.BuiltInType("Boolean", node.Location),
                FieldExpectationSyntax { Value: { } feVal } => _typed.TypeOf(feVal),
                FieldExpectationSyntax => _analysis.BuiltInType("Boolean", node.Location),
                BinaryPatternSyntax { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "&&" or "||" } =>
                    _analysis.BuiltInType("Boolean", node.Location),
                BinaryPatternSyntax { Operator: "+" or "-" or "*" or "/", Left: { } bpLeft, Right: { } bpRight } bp =>
                    SynthesizeBinaryPatternArithmetic(bp.Operator!, bpLeft, bpRight, bp.Location),
                UnaryPatternSyntax { Operator: "not" or "!" } => _analysis.BuiltInType("Boolean", node.Location),
                UnaryPatternSyntax { Operator: "-", Operand: { } upOp } up =>
                    _typed.TypeOf(upOp) is { } upType && HirReader.BuiltInBaseName(upType, _analysis) is { } upBase
                    && ConversionLattice.IsNumeric(upBase)
                        ? _analysis.BuiltInType(upBase, up.Location)
                        : null,
                NoneExpressionSyntax or NonePatternSyntax when expected is not null && IsBuiltIn(expected, "Option") => expected,
                SetExpressionSyntax set => _analysis.BindType(set.Type),
                ListExpressionSyntax { Elements.Count: 0 } when expected is not null && IsBuiltIn(expected, "List") => expected,
                ListPatternSyntax { Elements.Count: 0 } when expected is not null && IsBuiltIn(expected, "List") => expected,
                VerifyFactSequenceSyntax { Elements.Count: 0 } when expected is not null && IsBuiltIn(expected, "List") => expected,
                SomeExpressionSyntax { Value: { } someVal } some when _typed.TypeOf(someVal) is { } payload =>
                    _analysis.BuiltInType("Option", [payload], some.Location),
                SomePatternSyntax { Value: { } somePatVal } somePat when _typed.TypeOf(somePatVal) is { } patPayload =>
                    _analysis.BuiltInType("Option", [patPayload], somePat.Location),
                SomeExpressionSyntax or SomePatternSyntax when expected is not null && IsBuiltIn(expected, "Option") => expected,
                ListExpressionSyntax list when ElementJoin(list.Elements, list) is { } element =>
                    _analysis.BuiltInType("List", [element], list.Location),
                ListPatternSyntax listPat when ElementJoin(listPat.Elements, listPat) is { } patElement =>
                    _analysis.BuiltInType("List", [patElement], listPat.Location),
                VerifyFactSequenceSyntax seq when ElementJoin(seq.Elements, seq) is { } seqElement =>
                    _analysis.BuiltInType("List", [seqElement], seq.Location),
                ListExpressionSyntax or ListPatternSyntax or VerifyFactSequenceSyntax when expected is not null && IsBuiltIn(expected, "List") => expected,
                ConstructExpressionSyntax { Type: { } ctorType } when expected is not null
                    && SameDeclaration(_analysis.ConstructType(ctorType), expected) => expected,
                ConstructExpressionSyntax { Type.Name: "_Init" } when expected is not null => expected,
                ConstructExpressionSyntax { Type: { } ctorType } construct => _analysis.ConstructType(ctorType) ?? ConstructedVariant(construct, expected),
                NameExpressionSyntax { Name: { } idName } id when rootNames is not null && rootNames.TryGetValue(idName, out var named)
                    && _typed.SymbolOf(id) is Symbol.Parameter => named,
                NamePatternSyntax { Name: { } idName } id when rootNames is not null && rootNames.TryGetValue(idName, out var named)
                    && _typed.SymbolOf(id) is Symbol.Parameter => named,
                QualifiedNameExpressionSyntax or CallExpressionSyntax { Target: QualifiedNameExpressionSyntax }
                    when _typed.SymbolOf(node is CallExpressionSyntax { Target: { } target } ? target : node) is Symbol.BuiltIn { Name: var builtIn }
                    && builtIn.IndexOf('.') >= 0 =>
                    typer.Reader.Synthesize(node, EmptyScope, EmptyTypes, null, _analysis),
                NameExpressionSyntax or QualifiedNameExpressionSyntax or NamePatternSyntax or CasePatternSyntax
                    when _typed.SymbolOf(node) is { } symbol => SymbolType(symbol, node),
                CallExpressionSyntax { Target: (NameExpressionSyntax or QualifiedNameExpressionSyntax) and var callTarget } call
                    when _typed.SymbolOf(callTarget) is Symbol.Variant variant => _analysis.Relocate(variant.Owner, call.Location),
                CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: { Count: > 0 } path } callTarget } call
                    when _typed.SymbolOf(callTarget) is Symbol.Member { Owner: { } receiver } => MemberCall(call, receiver, path[^1]),
                CallExpressionSyntax { Target: MemberAccessExpressionSyntax member } call when ReceiverCallResult(call, member) is { } result => result,
                CallExpressionSyntax { Target: MemberAccessExpressionSyntax { Object: { } memberObj, MemberName: { } memberName } } call
                    when _typed.TypeOf(memberObj) is { } receiver
                    && RejectingReceiverCall(call, receiver, memberName) is { } success => success,
                CallExpressionSyntax call when CalledFunction(call) is { } callee =>
                    ExternContracts.GetEffectiveRejects(callee) is not null
                        ? _analysis.BindType(ExternContracts.GetSuccessType(callee))
                        : callee.ReturnType is { } returnType ? _analysis.BindType(returnType) : null,
                MatchExpressionSyntax or TernaryExpressionSyntax when Statements(node) => _analysis.BuiltInType("Unit", node.Location),
                FieldAssignmentSyntax { Path.Count: 1, Value: { } namedVal } => _typed.TypeOf(namedVal),
                MemberAccessExpressionSyntax { Object: { } accessObj, MemberName: { } accessName }
                    when _typed.TypeOf(accessObj) is { } objectType
                    && (_analysis.MemberTypeOf(objectType, accessName) ?? HirReader.AliasValue(objectType, accessName, _analysis)) is { } read =>
                    read,
                MemberAccessPatternSyntax { Object: { } accessObj, MemberName: { } accessName }
                    when _typed.TypeOf(accessObj) is { } objectType
                    && (_analysis.MemberTypeOf(objectType, accessName) ?? HirReader.AliasValue(objectType, accessName, _analysis)) is { } read =>
                    read,
                MemberAccessExpressionSyntax or QualifiedNameExpressionSyntax when _current is { } declaredSite
                    && typer.Reader.TypeNameOf(node, declaredSite.Scope, _analysis) is { } declared
                    && _analysis.BindTypeNamed(declared, node.Location) is { } named
                    && !HirReader.OpenContainer(named) => named,
                MatchExpressionSyntax or TableExpressionSyntax or TernaryExpressionSyntax when OwnedResultType(node) is { } owned => owned,
                MatchExpressionSyntax or TableExpressionSyntax or TernaryExpressionSyntax when expected is not null => expected,
                MatchExpressionSyntax or TableExpressionSyntax or TernaryExpressionSyntax => ResultJoin(node),
                _ => null,
            };
        }

        private BoundType? SynthesizeBinaryPatternArithmetic(string op, SyntaxView left, SyntaxView right, SourceLocation location)
        {
            var leftBase = HirReader.BuiltInBaseName(_typed.TypeOf(left), _analysis);
            var rightBase = HirReader.BuiltInBaseName(_typed.TypeOf(right), _analysis);
            if (op == "/")
            {
                return leftBase is not null && ConversionLattice.IsNumeric(leftBase)
                       && rightBase is not null && ConversionLattice.IsNumeric(rightBase)
                    ? _analysis.BuiltInType("Rational", location)
                    : null;
            }
            return leftBase is not null && rightBase is not null
                   && ConversionLattice.NumericJoin(leftBase, rightBase) is { } joined
                ? _analysis.BuiltInType(joined, location)
                : null;
        }

        private BoundType? OwnedResultType(SyntaxView branch)
        {
            if (typer._ownedRejectionLeaves.Count == 0)
                return null;
            foreach (var leaf in ResultFlow.Leaves(branch))
                if (typer._ownedRejectionLeaves.Contains(leaf)
                    && _typed.TypeOf(leaf) is { Identity: BoundTypeIdentity.BuiltIn { Name: "ValidationError" } } owned)
                    return _analysis.Relocate(owned, branch.Location);
            return null;
        }

        private BoundType? ReceiverCallResult(CallExpressionSyntax call, MemberAccessExpressionSyntax member)
        {
            if (member.Object is not { } obj || member.MemberName is not { } memberName
                || _analysis.ReceiverCallParameterSlots(member) is not { } slots
                || slots.Count != call.Arguments.Count + 1
                || slots[0] is not { } receiverSlot
                || _typed.TypeOf(obj) is not { } receiver
                || _analysis.BindType(receiverSlot.Type) is not { } declared
                || ConversionLattice.Between(receiver, declared, _analysis) is null
                || _analysis.CallReturnTypeRef(memberName) is not { } result)
                return null;
            return _analysis.BindType(result);
        }

        private BoundType? MemberRead(BoundType owner, string member, SourceLocation location) =>
            typer.Reader.SynthesizeMember(
                owner, member, location,
                _current?.Scope ?? EmptyScope,
                _current?.Types ?? EmptyTypes,
                _current?.BoundTypes, _analysis, _current?.Binders);

        private BoundType? MemberCall(CallExpressionSyntax call, BoundType receiverType, string member) =>
            (_current is { } site
                ? typer.Reader.SynthesizeMemberCall(
                    receiverType, member, call.Arguments, call.Location,
                    site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                : null)
            ?? RejectingReceiverCall(call, receiverType, member)
            ?? ConvertedReceiverCall(call, receiverType, member);

        /// <summary>A dotted value's receiver call whose function takes a type the value converts to, as
        /// <c>Hue.Red.Describe()</c> applies a <c>Describe(c: Color)</c>: the function's result.</summary>
        private BoundType? ConvertedReceiverCall(CallExpressionSyntax call, BoundType receiverType, string member)
        {
            if (typer.ReceiverFunction(call, member) is not { } declaration
                || typer.FunctionNamed(declaration.Module, declaration.Name) is not { Params: [{ Type: { } firstType }, ..] } callee
                || _analysis.BindType(firstType) is not { } slot
                || ConversionLattice.Between(receiverType, slot, _analysis) is null)
                return null;
            var bound = ExternContracts.GetEffectiveRejects(callee) is not null
                ? _analysis.BindType(ExternContracts.GetSuccessType(callee))
                : callee.ReturnType is { } returnType ? _analysis.BindType(returnType) : null;
            return bound is { } result
                ? _analysis.Relocate(result, call.Location)
                : null;
        }

        private BoundType? RejectingReceiverCall(CallExpressionSyntax call, BoundType receiverType, string member)
        {
            if (typer.FunctionSymbol(member) is not { } declaration
                || typer.FunctionNamed(declaration.Module, member) is not { Params: [{ Type: { } firstType }, ..] } callee
                || !ExternContracts.ReturnsResult(callee)
                || callee.Params.Count != call.Arguments.Count + 1
                || _analysis.BindType(firstType) is not { } slot
                || ConversionLattice.Between(receiverType, slot, _analysis) is null)
                return null;
            return _analysis.BindType(ExternContracts.GetSuccessType(callee)) is { } success
                ? _analysis.Relocate(success, call.Location)
                : null;
        }

        private BoundType? ResultJoin(SyntaxView branch)
        {
            var join = Join(branch, _typed.TypeOf, _analysis);
            var judgedOf = JoinTypeOf(ResultFlow.Leaves(branch).Concat(ResultFlow.Results(branch).Select(result => result.Node)), branch);
            var unjudged = Disagreement(branch, join, _typed.TypeOf, _analysis);
            _typed.RecordJoin(branch, join,
                judgedOf is null ? unjudged : Disagreement(branch, Join(branch, judgedOf, _analysis), judgedOf, _analysis), unjudged);
            if (judgedOf is not null && !_letValues.Contains(branch) && JoinRefusedAtItsInstance(branch, beside: true))
            {
                _ownJoinRefusals.Add(branch);
                return null;
            }
            return join is { Agrees: true, Unknown: false, Type: { } landing }
                ? _analysis.Relocate(landing, branch.Location)
                : HostJoin(branch);
        }

        private BoundType? HostJoin(SyntaxView branch) => Results(branch switch
        {
            TernaryExpressionSyntax conditional => IfBranchResults(conditional),
            MatchExpressionSyntax match => match.Arms.Select(arm => arm.Body).OfType<SyntaxView>(),
            TableExpressionSyntax table => table.Rows.Select(row => row.Result).OfType<SyntaxView>(),
            _ => [],
        }, branch);

        private Func<SyntaxView, BoundType?>? JoinTypeOf(IEnumerable<SyntaxView> results, SyntaxView? nested = null)
        {
            if (JoinTypes(results, _typed.TypeOf, _typed, _analysis) is not { } joined) return null;
            void Land(SyntaxView branch)
            {
                foreach (var inner in BranchResults(branch).Where(ResultFlow.Branches))
                {
                    if (BranchResults(inner).Any(part => Empty(part) && joined.TryGetValue(part, out var flat) && flat is null))
                    {
                        foreach (var part in JoinTypes(BranchResults(inner), _typed.TypeOf, _typed, _analysis) ?? [])
                            if (part.Value is not null && Empty(part.Key) && joined.TryGetValue(part.Key, out var flat) && flat is null)
                                joined[part.Key] = part.Value;
                    }
                    Land(inner);
                }
            }
            if (nested is not null) Land(nested);
            return node => joined.TryGetValue(Unwrap(node), out var type) ? type : _typed.TypeOf(node);
        }

        private BoundType? Results(IEnumerable<SyntaxView> results, SyntaxView branch, Func<SyntaxView, BoundType?>? typeOf = null)
        {
            var types = new List<BoundType>();
            foreach (var result in results.SelectMany(ResultFlow.Results))
            {
                if (result.Node is ReturnStatementSyntax or RejectStatementSyntax) continue;
                if ((typeOf ?? _typed.TypeOf)(result.Node) is not { } type)
                    return null;
                types.Add(result.Whole(type, _analysis));
            }
            return TypesJoin(types, branch);
        }

        private BoundType? TypesJoin(List<BoundType> types, SyntaxView branch)
        {
            if (SiblingJoin(types.Select(type => (branch, type)).ToList(), _analysis) is not null)
                return null;
            if (ConversionLattice.CommonType(types, _analysis) is { } common) return common;
            BoundType? join = null;
            foreach (var type in types)
            {
                join = join is null ? NumericJoin(type, type, branch.Location) : NumericJoin(join, type, branch.Location);
                if (join is null) return null;
            }
            return join;
        }

        private BoundType? NumericJoin(BoundType left, BoundType right, SourceLocation at)
        {
            if (_analysis.ResolveBaseType(left)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var leftName } } leftBase
                || _analysis.ResolveBaseType(right)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: var rightName } } rightBase)
                return null;
            if (leftBase.TypeArguments.Count == 0 && rightBase.TypeArguments.Count == 0)
                return ConversionLattice.NumericJoin(leftName, rightName) is { } scalar ? _analysis.BuiltInType(scalar, at) : null;
            if (!string.Equals(leftName, rightName, StringComparison.Ordinal)
                || !string.Equals(leftName, "Option", StringComparison.Ordinal)
                || leftBase.TypeArguments.Count != rightBase.TypeArguments.Count)
                return null;
            var arguments = new List<BoundType>();
            for (var i = 0; i < leftBase.TypeArguments.Count; i++)
            {
                var a = leftBase.TypeArguments[i];
                var b = rightBase.TypeArguments[i];
                if (ModuleAnalysis.SameType(a, b)) { arguments.Add(a); continue; }
                if (NumericJoin(a, b, at) is not { } argument) return null;
                arguments.Add(argument);
            }
            return _analysis.BuiltInType(leftName, arguments, at);
        }

        private BoundType? ConstructedVariant(ConstructExpressionSyntax construct, BoundType? expected)
        {
            if (construct.Type?.Name is not { } name)
                return null;
            if (name.IndexOf('.') >= 0)
                return HirReader.VariantReferenceOf(
                    construct, _current?.Scope ?? EmptyScope, _analysis);
            return typer.VariantOf(name, expected) is Symbol.Variant variant ? variant.Owner : null;
        }

        private string? HiddenCaseOwnerHint(ConstructExpressionSyntax construct)
        {
            if (construct.Type?.Name is not { } name)
                return null;
            if (typer.VisibleVariantOwners(name).Count > 0)
                return null;
            // The binder's injection scope decides the cases, so an extern's `Unexpected` counts.
            var imports = ImportsOf(typer._module);
            var owners = (
                    from module in _analysis.VisibleModules
                    from declaration in DeclarationsOf(module)
                    where declaration is UnionDeclarationSyntax or ErrorDeclarationSyntax && VisibilityRules.IsImportable(declaration)
                    let owner = VariantDomains.DeclaredTypeName(declaration)
                    where owner is not null
                        && imports.Any(import =>
                            import.ModulePath == module.Name && import.TypeList.Count > 0 && !import.TypeList.Contains(owner, StringComparer.Ordinal))
                        && _analysis.BindTypeIn(owner, module.Name, construct.Location) is { } type
                        && _analysis.VariantDomainOf(type, typer.InjectionScope) is { } domain
                        && domain.TypeCaseOf(name) is null && domain.PayloadOf(name) is { Count: > 0 }
                    select new BoundTypeIdentity.Declared(module.Name, owner))
                .Distinct()
                .OrderBy(owner => $"{owner.ModuleName}.{owner.Name}", StringComparer.Ordinal)
                .ToList();
            if (owners.Count == 0)
                return null;

            var modules = owners.Select(owner => owner.ModuleName).Distinct().ToList();
            return $": `{name}` is a case of {Join(owners.Select(owner => $"{owner.ModuleName}.{owner.Name}"))}, which the import "
                + $"{(modules.Count == 1 ? "list" : "lists")} of {Join(modules)} {(modules.Count == 1 ? "leaves" : "leave")} out; add "
                + string.Join(" or ", owners.Select(owner => $"`{owner.Name}` to the list of `{owner.ModuleName}`"));

            static string Join(IEnumerable<string> labels)
            {
                var list = labels.Select(label => $"`{label}`").ToList();
                return list.Count == 1 ? list[0] : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1];
            }
        }

        private bool ExpectedRejection(SyntaxView form, ImmutableDictionary<string, Symbol> env, BoundType? channel)
        {
            if (!typer._expectedRejections.Contains(form)) return false;
            var target = rowOwner is not null
                ? RejectionForms.ResolveTarget(form, RejectionChannels.Of(rowOwner, _analysis.RejectionDomains), _analysis.RejectionScope)
                : channel is null
                    && typer._transitionExpectedBlocks.TryGetValue(form, out var block)
                    && TransitionRejections.BlockErrors(block, _analysis, _typed) is { Count: 1 } errors
                    ? RejectionForms.ResolveTarget(form, RejectionHeads.SingleChannel(errors[0]), _analysis.RejectionScope)
                : channel is null
                    && typer._factExpectedGroups.TryGetValue(form, out var group)
                    && TransitionRejections.FactError(group, _analysis, _typed) is { } factError
                    ? RejectionForms.ResolveTarget(form, RejectionHeads.SingleChannel(factError), _analysis.RejectionScope)
                    : RejectionForms.ResolveTarget(form, channel?.Name.Head, _analysis.RejectionScope);
            if (target.Kind is RejectionTargetKind.Resolved or RejectionTargetKind.ForeignOwner
                && target.Domain is { IsAliasRejection: true })
            {
                OpaqueRejection(form, env);
                return true;
            }
            if (target.Kind is not (RejectionTargetKind.Resolved or RejectionTargetKind.ForeignOwner)
                || target.Domain is not { IsAliasRejection: false, DeclaringModule: { } module } domain
                || target.Member is not { } member
                || _analysis.BindTypeIn(domain.Name, module, form.Location) is not { } owner)
                return false;
            var symbol = new Symbol.Variant(owner, member.Name);
            var head = form switch { CallExpressionSyntax { Target: { } callTarget } => callTarget, ConstructExpressionSyntax { Type: { } ctorType } => ctorType, _ => form };
            _typed.RecordSymbol(head, symbol);
            _typed.RecordSymbol(form, symbol);
            _typed.RecordType(head, owner);
            switch (form)
            {
                case CallExpressionSyntax call:
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        if (call.Arguments[i] is LambdaExpressionSyntax lambda) RefuseCallback(lambda, head);
                        var field = i < member.Fields.Count ? member.Fields[i] : null;
                        typer.Source(call.Arguments[i], $"payload {i + 1} of variant '{target.Form.Spelling}'");
                        Value(call.Arguments[i], env, field is null ? null : _analysis.BindTypeIn(field.Type, module));
                    }
                    break;
                case ConstructExpressionSyntax construct:
                    foreach (var assignment in construct.Assignments)
                    {
                        if (assignment.Value is not { } val) continue;
                        var field = assignment.Path.Count == 1 ? member.Fields.FirstOrDefault(f => f.Name == assignment.Path[0]) : null;
                        if (field is not null) typer.Source(val, $"field '{field.Name}' of '{domain.Name}'");
                        Value(val, env, field is null ? null : _analysis.BindTypeIn(field.Type, module));
                    }
                    break;
            }
            _typed.RecordType(form, owner);
            _typed.RecordConversion(form, Conversion.None.Instance);
            return true;
        }

        private bool ReadsAField(SyntaxView form, ImmutableDictionary<string, Symbol> env)
        {
            var site = sites.Find(form) ?? _current;
            return RejectionForms.FieldHeaded(
                form,
                name => env.TryGetValue(name, out var head) && head is not Symbol.Capability,
                name => site is { } bound ? ValueHeadedQualifiedNames.HeadType(bound, name) : null,
                _analysis);
        }

        private bool ReadsFunctionCheckValue(SyntaxView form, ImmutableDictionary<string, Symbol> env) =>
            typer._functionCheckHeads.Contains(form)
            && (Analysis.ObligationPolicy.ObligationPolicyFunctions.FunctionCheckReadsMemberValue(
                form is MemberAccessExpressionSyntax,
                form is QualifiedNameExpressionSyntax { Parts.Count: > 0 } path
                    && TransitionRejections.IsValue(env.GetValueOrDefault(path.Parts[0]), path.Parts[0]))
                || form is QualifiedNameExpressionSyntax example
                    && typer.ResolvePath(example.Parts, env, sites.Find(form) ?? _current)
                        is Symbol.Example or Symbol.Member { ExampleOwner: not null }
                || form is NameExpressionSyntax { Name: { } name } && typer._clauseFreeCheckLeaves.Contains(form)
                    && TransitionRejections.IsValue(env.GetValueOrDefault(name), name));

        private static bool ReadsLocalRejectionHead(SyntaxView node, ImmutableDictionary<string, Symbol> env)
        {
            var head = node is CallExpressionSyntax { Target: { } callTarget } ? callTarget : node;
            return head is NameExpressionSyntax { Name: { } idName } && TransitionRejections.IsValue(env.GetValueOrDefault(idName), idName)
                || head is QualifiedNameExpressionSyntax { Parts.Count: > 0 } path
                    && TransitionRejections.IsValue(env.GetValueOrDefault(path.Parts[0]), path.Parts[0]);
        }

        private void OpaqueRejection(SyntaxView form, ImmutableDictionary<string, Symbol> env)
        {
            var payload = DeclaredPayload(form);
            switch (form)
            {
                case CallExpressionSyntax { Target: { } target } call:
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        if (call.Arguments[i] is LambdaExpressionSyntax lambda) RefuseCallback(lambda, target);
                        Value(call.Arguments[i], env, i < payload.Count ? payload[i].Type : null);
                    }
                    break;
                case ConstructExpressionSyntax construct:
                    foreach (var assignment in construct.Assignments)
                        if (assignment.Value is { } val)
                            Value(val, env, assignment.Path is [var name] ? payload.FirstOrDefault(field => field.Name == name).Type : null);
                    break;
            }
            OpaqueRejectionHead(form);
        }

        /// <summary>The payload fields of the case a check rejects with, as the error that its qualifier names declares
        /// them; empty when no error does.</summary>
        private IReadOnlyList<(string Name, BoundType? Type)> DeclaredPayload(SyntaxView form)
        {
            if (RejectionForms.Resolve(form) is not { } written) return [];
            var opaque = new BoundVariantSymbol(_analysis.BuiltInType("ValidationError", form.Location), written.Variant);
            return HirBinder.WrittenErrorOwner(opaque, form, _analysis) is { } owner
                && _analysis.ResolvedDeclarationOf(owner) is { } error
                    ? _analysis.CaseFieldsOf(error, written.Variant) ?? []
                    : [];
        }

        private void OpaqueRejectionHead(SyntaxView form)
        {
            var validation = _analysis.BuiltInType("ValidationError", form.Location);
            var head = form switch
            {
                CallExpressionSyntax { Target: { } callTarget } => callTarget,
                ConstructExpressionSyntax { Type: { } ctorType } => ctorType,
                _ => form,
            };
            var owner = typer._rejectionOwners.TryGetValue(form, out var declared) ? declared : validation;
            if (head is NameExpressionSyntax { Name: { } idName })
                _typed.RecordSymbol(head, new Symbol.Variant(owner, idName));
            else if (head is QualifiedNameExpressionSyntax { Parts.Count: > 0 } qHead)
                _typed.RecordSymbol(head, new Symbol.Variant(owner, qHead.Parts[^1]));
            if (form is ConstructExpressionSyntax { Type: { } type })
                _typed.RecordType(type, validation);
            _typed.RecordType(form, validation);
            _typed.RecordConversion(form, Conversion.None.Instance);
            if (head.Equals(form) && !typer._expectedRejections.Contains(form)
                && RejectionForms.Resolve(form) is { Owner: not null } written
                && RejectionHeads.Judge(written, ChannelSet.Empty, _analysis.RejectionScope)
                    .WrittenOwner?.PayloadOf(written.Variant) is { Count: > 0 } fields)
                PayloadHole(form, fields);
        }

        private static IEnumerable<SyntaxView> ReadMerges(SyntaxView value)
        {
            switch (Unwrap(value))
            {
                case ListExpressionSyntax list:
                    yield return list;
                    foreach (var merge in list.Elements.SelectMany(ReadMerges)) yield return merge;
                    break;
                case VerifyFactSequenceSyntax seq:
                    yield return seq;
                    foreach (var merge in seq.Elements.SelectMany(ReadMerges)) yield return merge;
                    break;
                case SomeExpressionSyntax { Value: { } someVal }:
                    foreach (var merge in ReadMerges(someVal)) yield return merge;
                    break;
                case TernaryExpressionSyntax conditional when !Statements(conditional):
                    yield return conditional;
                    foreach (var merge in IfBranchResults(conditional).SelectMany(ReadMerges)) yield return merge;
                    break;
                case MatchExpressionSyntax match when !Statements(match):
                    yield return match;
                    foreach (var merge in match.Arms.Select(arm => arm.Body).OfType<SyntaxView>().SelectMany(ReadMerges)) yield return merge;
                    break;
                case TableExpressionSyntax table:
                    yield return table;
                    foreach (var merge in table.Rows.Select(row => row.Result).OfType<SyntaxView>().SelectMany(ReadMerges)) yield return merge;
                    break;
                case ConstructExpressionSyntax map when OpenMap(map):
                    yield return map;
                    break;
            }
        }

        private static bool Statements(SyntaxView node)
        {
            IEnumerable<SyntaxView> branches = node switch
            {
                MatchExpressionSyntax match => match.Arms.Select(arm => arm.Body).OfType<SyntaxView>(),
                TernaryExpressionSyntax conditional => IfBranchResults(conditional),
                _ => [],
            };
            return branches.All(StatementBranch);
        }

        private static bool StatementBranch(SyntaxView branch) =>
            Unwrap(branch) switch
            {
                BlockSyntax => true,
                MatchExpressionSyntax nested => Statements(nested),
                ReturnStatementSyntax or RejectStatementSyntax or EmitStatementSyntax or LetStatementSyntax or IfStatementSyntax => true,
                _ => false,
            };

        private FunctionDeclarationSyntax? CalledFunction(CallExpressionSyntax call) =>
            call.Target is { } target && _typed.SymbolOf(target) is Symbol.Declaration declaration && !typer.NamesAHiddenFunction(declaration)
                ? typer.FunctionNamed(declaration.Module, declaration.Name)
                : null;

        private void PathPrefixes(QualifiedNameExpressionSyntax path, ImmutableDictionary<string, Symbol> env)
        {
            if (!ValueHead(path.Parts, env, _current) && typer.ConstantRoot(path.Parts) is { } constant)
            {
                _typed.RecordPathConstantRoot(path.Location, constant);
                if (constant.Type is { } constantType)
                    _typed.RecordPathPrefix(path.Location, constant.Parts, constantType);
            }
            for (var count = path.Parts.Count - 1; count >= 2; count--)
            {
                IReadOnlyList<string> prefixParts = [.. path.Parts.Take(count)];
                switch (typer.ResolvePath(prefixParts, env, _current))
                {
                    case Symbol.Member prefixMember
                        when (prefixMember.Owner is null || ValueHead(path.Parts, env, _current))
                        && _analysis.ConstructType(string.Join(".", prefixParts.Take(count - 1))) is { } rejectionOwner
                        && !_analysis.NamesAnExample(prefixParts, count - 1)
                        && _analysis.InlineRejectionOwner(rejectionOwner, prefixParts[^1]) is { } declaringOwner
                        && !HeadValueDeclares(path.Parts, env)
                        && (rejectionOwner.Identity != declaringOwner || ValueHead(path.Parts, env, _current)):
                        _typed.RecordPathPrefixRejection(path.Location, count, declaringOwner);
                        break;
                    case Symbol.Member member:
                        if (count == 2 && member.Owner is { } headType)
                            _typed.RecordPathPrefix(path.Location, 1, headType);
                        if (MemberSymbolType(member, prefixParts, path.Location) is { } type)
                            _typed.RecordPathPrefix(path.Location, count, type);
                        break;
                    case Symbol.Variant variant:
                        _typed.RecordPathPrefixCase(path.Location, count, variant);
                        break;
                }
            }
        }

        private bool HeadValueDeclares(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env)
        {
            if (parts.Count < 2 || !ValueHead(parts, env, _current))
                return false;
            var headType = (env.TryGetValue(parts[0], out var bound) ? typer.BindingType(bound) : null)
                ?? (_current is { } here && here.BoundTypes.TryGetValue(parts[0], out var declared) ? declared : null)
                ?? (_current is { } at
                    ? HirReader.SynthesizeIdentifier(parts[0], NoLocation, at.Scope, at.Types, at.BoundTypes, _analysis)
                    : null);
            return headType is null || _analysis.MemberTypeOf(headType, parts[1]) is not null;
        }

        private BoundType? MemberSymbolType(Symbol.Member member, IReadOnlyList<string>? pathParts, SourceLocation location) =>
            member.Owner is { } owner
                ? _analysis.MemberTypeOf(owner, member.Name)
                    ?? MemberRead(owner, member.Name, location)
                    ?? HirReader.AliasValue(owner, member.Name, _analysis)
                : pathParts is not null
                    ? _analysis.InlineRejectionValueMemberTypeOf(pathParts)
                    : null;

        private BoundType? SymbolType(Symbol symbol, SyntaxView node) => symbol switch
        {
            Symbol.ArmBinder binder => _typed.TypeOf(binder.Binder),
            Symbol.Variant variant => _analysis.Relocate(variant.Owner, node.Location),
            Symbol.Let let => _typed.TypeOf(let.Statement),
            Symbol.LambdaParam parameter => _typed.TryGetLambdaParameter(parameter.Lambda, parameter.Index, out var type) ? type : null,
            Symbol.Example example => _analysis.Relocate(example.Owner, node.Location),
            Symbol.Member member => MemberSymbolType(
                member,
                node switch
                {
                    QualifiedNameExpressionSyntax path => path.Parts,
                    CasePatternSyntax casePath => casePath.Parts,
                    _ => null,
                },
                node.Location),
            Symbol.Capability capability when Capabilities.DeclaredType(capability.Name) is { } slot =>
                _analysis.BindType(slot),
            Symbol.Declaration declaration => typer.TypeOfConstant(declaration),
            _ => null,
        };

        private bool TakesItsSlot(SyntaxView node, ImmutableDictionary<string, Symbol> env) => node switch
        {
            NameExpressionSyntax { Name: { } idName } => BareVariantName(idName, env) || typer.SubjectMemberSpelledLikeAVariant(idName, env),
            NamePatternSyntax { Name: { } idName } => BareVariantName(idName, env) || typer.SubjectMemberSpelledLikeAVariant(idName, env),
            CasePatternSyntax { Parts: [var single], HeadTypeArguments.Count: 0 } => BareVariantName(single, env) || typer.SubjectMemberSpelledLikeAVariant(single, env),
            CallExpressionSyntax { Target: NameExpressionSyntax { Name: { } targetName } } => BareVariantName(targetName, env) && typer.FunctionSymbol(targetName) is null,
            ConstructExpressionSyntax { Type: { Name: { } name } ctorType } => name.IndexOf('.') < 0
                && _analysis.ConstructType(ctorType) is null && BareVariantName(name, env),
            CallExpressionSyntax { Target: { } foldTarget, Arguments: [var seed, LambdaExpressionSyntax] } when CalledMember(foldTarget) == "fold" =>
                HoleShaped(seed) || TakesItsSlot(seed, env),
            QualifiedNameExpressionSyntax path => UnspelledGenericVariant(path, env),
            CasePatternSyntax { Parts.Count: >= 2 } path => UnspelledGenericVariant(path.Parts, path.HeadTypeArguments.Count, path.Location, env),
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax path } => UnspelledGenericVariant(path, env),
            _ => false,
        };

        private BoundType? InstantiatedBinding(SyntaxView node)
        {
            if (node is not NameExpressionSyntax
                || _typed.SymbolOf(node) is not { } local || local is not (Symbol.Let or Symbol.ArmBinder)
                || typer.BindingType(local) is not { } recorded
                || Unfinished(recorded))
                return null;
            var scoped = _current is { } site
                ? typer.Reader.Synthesize(node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                : null;
            return scoped is not null && UnfinishedWithin(scoped) && !ModuleAnalysis.SameType(scoped, recorded)
                ? _analysis.Relocate(recorded, node.Location)
                : null;
        }

        private bool Unfinished(BoundType type) =>
            MentionsTypeParameter(type)
            || HirReader.OpenContainer(type)
            || type.TypeArguments.Count == 0
               && (_analysis.GenericUnionOf(type) is not null
                   || _analysis.ResolveBaseType(type)?.Base is { TypeArguments.Count: 0 } resolved
                      && _analysis.DeclarationOf(resolved) is { Arity: > 0, Declaration: RecordDeclarationSyntax });

        private bool UnfinishedWithin(BoundType type) => Unfinished(type) || type.TypeArguments.Any(UnfinishedWithin);

        internal static bool MentionsTypeParameter(BoundType type) =>
            type.Identity is BoundTypeIdentity.TypeParameter || type.TypeArguments.Any(MentionsTypeParameter);

        private bool UnspelledGenericVariant(QualifiedNameExpressionSyntax path, ImmutableDictionary<string, Symbol> env) =>
            UnspelledGenericVariant(path.Parts, path.HeadTypeArguments.Count, path.Location, env);

        private bool UnspelledGenericVariant(IReadOnlyList<string> parts, int headTypeArgumentCount, SourceLocation location, ImmutableDictionary<string, Symbol> env) =>
            parts.Count == 2 && headTypeArgumentCount == 0 && !ValueHead(parts, env, _current)
            && _analysis.ConstructType(parts[0], location) is { } owner
            && _analysis.GenericUnionOf(owner) is not null
            && _analysis.VariantDomainOf(owner, typer.InjectionScope)?.Declares(parts[1]) == true;

        private bool BareVariantName(string name, ImmutableDictionary<string, Symbol> env) =>
            !env.ContainsKey(name) && _current?.Binders.Contains(name) != true && typer.VisibleVariantOwners(name).Count > 0;

        private static string? CalledMember(SyntaxView? target) => target switch
        {
            MemberAccessExpressionSyntax member => member.MemberName,
            MemberAccessPatternSyntax member => member.MemberName,
            QualifiedNameExpressionSyntax { Parts.Count: > 1 } path => path.Parts[^1],
            CasePatternSyntax { Parts.Count: > 1 } path => path.Parts[^1],
            _ => null,
        };

        private void RecordMappedResults(SyntaxView value)
        {
            var node = Unwrap(value);
            _typed.RecordMappedResult(node);
            if (ResultFlow.Branches(node))
            {
                foreach (var leaf in ResultFlow.Leaves(node))
                    RecordMappedResults(leaf);
                return;
            }
            switch (node)
            {
                case SomeExpressionSyntax { Value: { } someVal }:
                    RecordMappedResults(someVal);
                    return;
                case ListExpressionSyntax literal:
                    foreach (var element in literal.Elements)
                        RecordMappedResults(element);
                    return;
                case VerifyFactSequenceSyntax seq:
                    foreach (var element in seq.Elements)
                        RecordMappedResults(element);
                    return;
                case CallExpressionSyntax { Arguments: [var repeated, _] } when ListBuilders.IsRepeat(node):
                    RecordMappedResults(repeated);
                    return;
            }
            if (ListBuilders.AddedTo(node) is var (receiver, added))
            {
                RecordMappedResults(receiver);
                RecordMappedResults(added);
            }
            else if (ResultFlow.ElementCallbackBody(node) is { } body)
                RecordMappedResults(body);
        }

        private static bool LiteralShaped(SyntaxView node) => Unwrap(node) switch
        {
            LiteralExpressionSyntax or LiteralPatternSyntax => true,
            UnaryExpressionSyntax { Operator: "-", Operand: LiteralExpressionSyntax } => true,
            UnaryPatternSyntax { FoldedSignedLiteral: not null } => true,
            UnaryPatternSyntax { Operator: "-", Operand: LiteralPatternSyntax } => true,
            SomeExpressionSyntax { Value: { } someVal } => LiteralShaped(someVal),
            SomePatternSyntax { Value: { } somePatVal } => LiteralShaped(somePatVal),
            // A list of constants: `[Some(4), None]` beside a declared list.
            ListExpressionSyntax list => list.Elements.Count > 0 && list.Elements.All(item => LiteralShaped(item) || HoleShaped(item)),
            ListPatternSyntax listPat => listPat.Elements.Count > 0 && listPat.Elements.All(item => LiteralShaped(item) || HoleShaped(item)),
            VerifyFactSequenceSyntax seq => seq.Elements.Count > 0 && seq.Elements.All(item => LiteralShaped(item) || HoleShaped(item)),
            _ => false,
        };

        private static bool HoleShaped(SyntaxView? node) => node is not null && Unwrap(node) switch
        {
            NoneExpressionSyntax or NonePatternSyntax => true,
            ListExpressionSyntax list => list.Elements.All(HoleShaped),
            ListPatternSyntax listPat => listPat.Elements.All(HoleShaped),
            VerifyFactSequenceSyntax seq => seq.Elements.All(HoleShaped),
            SomeExpressionSyntax { Value: { } someVal } => HoleShaped(someVal),
            SomePatternSyntax { Value: { } somePatVal } => HoleShaped(somePatVal),
            TernaryExpressionSyntax conditional => HoleShaped(conditional.ThenBranch) && HoleShaped(conditional.ElseBranch),
            MatchExpressionSyntax match => match.Arms.All(arm => HoleShaped(arm.Body)),
            CallExpressionSyntax { Target: QualifiedNameExpressionSyntax { Parts: ["List", "Repeat"] }, Arguments: [var repeated, _] } =>
                HoleShaped(repeated),
            _ => false,
        };

        private BoundType? ElementJoin(IReadOnlyList<SyntaxView> elements, SyntaxView list) => Results(elements, list);

        private BoundType? JoinedParts(IReadOnlyList<SyntaxView> parts, SyntaxView at, Func<SyntaxView, BoundType?>? judged) =>
            judged is null ? Results(parts, at)
            : parts.Select(judged).ToList() is var types && types.All(type => type is not null)
                ? TypesJoin([.. types.OfType<BoundType>()], at)
                : null;

        private bool BindEvidence(BoundType pattern, BoundType actual, string module, string declaration,
            Dictionary<string, List<BoundType>> bindings, SyntaxView at)
        {
            var agrees = true;
            var found = _evidencePairs.GetOrCreateValue(bindings);
            void Refuse(BoundType earlier, BoundType other, IReadOnlyList<ConversionLattice.SiblingPair> pairs)
            {
                WithdrawSlotRefusals(at, pairs);
                foreach (var pair in pairs)
                    SiblingHole(at, SiblingJoinMessage(pair));
                if (_holes.Exists(hole => hole.Node.Equals(at) && hole.Code == DiagnosticCodes.DistinctAliasMixing))
                    _evidenceRefusals.Add(at);
                if (agrees)
                    _typed.RecordJoin(at, new BranchJoin(false, null, false, [(at, earlier), (at, other)]) { RefusedSiblings = true }, null);
                agrees = false;
            }
            ModuleAnalysis.BindTypeParameters(pattern, actual, module, declaration, bindings, (earlier, other) =>
            {
                var pairs = ConversionLattice.AllSiblings(earlier, other, _analysis);
                if (pairs.Count == 0) return false;
                found.Add((earlier, other, pairs));
                Refuse(earlier, other, pairs);
                return true;
            }, (evidence, repeat) =>
            {
                foreach (var (first, second, pairs) in found)
                {
                    var earlier = ModuleAnalysis.SameType(first, repeat) ? second
                        : ModuleAnalysis.SameType(second, repeat) ? first : null;
                    if (earlier is null || !evidence.Any(type => ModuleAnalysis.SameType(type, earlier))) continue;
                    Refuse(earlier, repeat, pairs);
                    return;
                }
            });
            return agrees;
        }

        private readonly ConditionalWeakTable<Dictionary<string, List<BoundType>>,
            List<(BoundType First, BoundType Second, IReadOnlyList<ConversionLattice.SiblingPair> Pairs)>> _evidencePairs = new();

        private void WithdrawSlotRefusals(SyntaxView at, IReadOnlyList<ConversionLattice.SiblingPair> pairs)
        {
            var index = _holes.FindIndex(hole => hole.Node.Equals(at));
            if (index >= 0
                && _holes[index].Code is DiagnosticCodes.DeclaredTypeMismatch or DiagnosticCodes.DistinctAliasMixing
                && _expectedAt.TryGetValue(at, out var slot)
                && _typed.TypeOf(at) is { } source
                && ConversionLattice.Siblings(source, slot, _analysis) is { } held
                && pairs.Any(pair => SamePair(pair, held)))
                Retract(index, index + 1);
        }

        /// <summary>Withdraws each refusal of <paramref name="refused"/> at a slot within <paramref name="parts"/>, whose
        /// merge or comparison is refused instead.</summary>
        private void WithdrawSlotRefusalsWithin(IReadOnlyList<SyntaxView> parts, ConversionLattice.SiblingPair refused)
        {
            for (var index = _holes.Count - 1; index >= 0; index--)
            {
                var node = _holes[index].Node;
                if (_holes[index].Code is DiagnosticCodes.DeclaredTypeMismatch or DiagnosticCodes.DistinctAliasMixing
                    && parts.Any(part => BringsEvidence(part, node))
                    && _expectedAt.TryGetValue(node, out var slot)
                    && _typed.TypeOf(node) is { } source
                    && ConversionLattice.Siblings(source, slot, _analysis) is { } pair
                    && SamePair(pair, refused))
                    Retract(index, index + 1);
            }
        }

        private BoundType AgreeingInstance(BoundType owner, string module, string declaration, IReadOnlyList<string> parameters,
            Dictionary<string, List<BoundType>> bindings) =>
            owner with
            {
                TypeArguments = [.. parameters.Select(parameter =>
                    bindings.TryGetValue(parameter, out var evidence) && !MentionsAParameter(evidence[0])
                    && ConversionLattice.SiblingsAmong(evidence, _analysis) is null
                        ? evidence[0]
                        : BoundType.Made(parameter, new BoundTypeIdentity.TypeParameter(module, declaration, parameter), [], new SourceLocation(0, 0)))],
            };

        private static BoundType FirstEvidenceInstance(BoundType agreeing, IReadOnlyList<string> parameters,
            Dictionary<string, List<BoundType>> bindings) =>
            agreeing with
            {
                TypeArguments = [.. agreeing.TypeArguments.Select((argument, index) =>
                    argument.Identity is BoundTypeIdentity.TypeParameter
                    && bindings.TryGetValue(parameters[index], out var evidence) && !MentionsAParameter(evidence[0])
                        ? evidence[0]
                        : argument)],
            };

        private void RetractHolesWithin(int start, IReadOnlyList<SyntaxView> values)
        {
            for (var index = _holes.Count - 1; index >= start; index--)
            {
                var node = _holes[index].Node;
                if (!values.Any(value => value.Equals(node) || Holds(value, node, 0, int.MaxValue)))
                    continue;
                _followers.Add(node.Node);
                Retract(index, index + 1);
            }
        }

        private static bool SamePair(ConversionLattice.SiblingPair left, ConversionLattice.SiblingPair right) =>
            ModuleAnalysis.SameType(left.Value, right.Value) && ModuleAnalysis.SameType(left.Slot, right.Slot)
            || ModuleAnalysis.SameType(left.Value, right.Slot) && ModuleAnalysis.SameType(left.Slot, right.Value);

        private bool RefuseInheritedEvidence(SyntaxView node)
        {
            if (GenericFields(node) is not (var module, var declaration, _, _, _, var fields))
                return false;
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            var withdrawn = new List<(ReportedHole Hole, bool Declaration)>();
            for (var index = _holes.Count - 1; index >= 0; index--)
            {
                var hole = _holes[index];
                if (hole.Code == DiagnosticCodes.DeclaredTypeMismatch
                    && fields.Any(part => BringsEvidence(part.Value, hole.Node)))
                {
                    withdrawn.Add((hole, _declarationHoles.Contains(hole.Node)));
                    Retract(index, index + 1);
                }
            }
            var refused = false;
            foreach (var (pattern, value, _) in fields)
                if (EvidenceType(value) is { } actual && !BindEvidence(pattern, actual, module, declaration, bindings, value))
                    refused = true;
            bool Agrees(BoundType pattern) => pattern.Identity is BoundTypeIdentity.TypeParameter parameter
                ? !bindings.TryGetValue(parameter.Name, out var evidence) || ConversionLattice.SiblingsAmong(evidence, _analysis) is null
                : pattern.TypeArguments.All(Agrees);
            var readersSlot = _pinnedValues > 0 && (!_peerSlot.TryGetValue(node, out var given) || given is null);
            for (var i = withdrawn.Count - 1; i >= 0; i--)
            {
                var (hole, declarationHole) = withdrawn[i];
                if (refused && (readersSlot || !fields.Any(part => Agrees(part.Pattern) && BringsEvidence(part.Value, hole.Node))))
                    continue;
                Hole(hole.Node, hole.Message, hole.Code);
                if (declarationHole) _declarationHoles.Add(hole.Node);
            }
            if (!refused) return false;
            Hole(node, null);
            RefusedConstructions[node] = [.. fields.Where(part => !Agrees(part.Pattern)).Select(part => part.Value)];
            return true;
        }

        private (string Module, string Declaration, BoundType Owner, IReadOnlyList<string> Parameters, bool Shape,
            List<(BoundType Pattern, SyntaxView Value, string Name)> Fields)? GenericFields(SyntaxView node)
        {
            IEnumerable<FieldAssignmentSyntax> assignments;
            IReadOnlyList<VariantField>? declared;
            string module, declaration;
            IReadOnlyList<string> parameters;
            BoundType owner;
            if (node is ConstructExpressionSyntax { Type: { } openType } open && OpenGeneric(open) is { } generic)
                (assignments, declared, module, declaration, parameters, owner) =
                    (open.Assignments, _analysis.ConstructFields(openType), generic.Module, generic.Name, generic.Parameters, generic.Owner);
            else if (node is ConstructExpressionSyntax brace && GenericBraceVariant(brace, null) is { } variant)
            {
                (module, declaration, parameters) = _analysis.GenericUnionOf(variant.Owner)!.Value;
                owner = _analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner;
                (assignments, declared) = (brace.Assignments, _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant.Name));
            }
            else
                return null;
            var fields = new List<(BoundType Pattern, SyntaxView Value, string Name)>();
            foreach (var assignment in assignments)
                if (assignment.Path.Count == 1 && assignment.Value is { } val
                    && declared?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } pattern)
                    fields.Add((pattern, val, field.Name));
            return (module, declaration, owner, parameters, node is ConstructExpressionSyntax shape && OpenGeneric(shape) is not null, fields);
        }

        private void GivePeerSlots(SyntaxView node, BoundType? given)
        {
            if (GenericFields(node) is (var module, var declaration, var owner, var parameters, var shape, var fields))
            {
                var instance = given is not null && _analysis.ResolveBaseType(given)?.Base is { } slot && slot.Identity == owner.Identity
                    ? slot : null;
                var bound = given is null ? fields.Select(field => OwnType(field.Value) is { } own ? Bound(field.Pattern, own) : null).ToList() : null;
                for (var i = 0; i < fields.Count; i++)
                {
                    var (pattern, value, name) = fields[i];
                    if (!MentionsTypeParameter(pattern)) continue;
                    var self = i;
                    // A parameter that no peer field gives keeps the field's slot open.
                    var at = given is not null ? instance : owner with
                    {
                        TypeArguments = [.. parameters.Select(parameter => bound!.Where((_, peer) => peer != self)
                            .Select(peer => peer?.TryGetValue(parameter, out var types) == true && types.Count == 1 && !MentionsAParameter(types[0]) ? types[0] : null)
                            .FirstOrDefault(type => type is not null)
                            ?? BoundType.Made(parameter, new BoundTypeIdentity.TypeParameter(module, declaration, parameter), [], new SourceLocation(0, 0)))],
                    };
                    var fieldSlot = at is null ? null : shape ? _analysis.MemberTypeOf(at, name) : _analysis.Instantiated(pattern, at);
                    _peerSlot[value] = fieldSlot is null || MentionsTypeParameter(fieldSlot) ? null : fieldSlot;
                }
                Dictionary<string, List<BoundType>> Bound(BoundType declared, BoundType type)
                {
                    var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
                    ModuleAnalysis.BindTypeParameters(declared, type, module, declaration, bindings);
                    return bindings;
                }
                return;
            }
            IReadOnlyList<SyntaxView> parts = node switch
            {
                ListExpressionSyntax list => list.Elements,
                VerifyFactSequenceSyntax seq => seq.Elements,
                ConstructExpressionSyntax map when OpenMap(map) => map.Assignments.Select(entry => entry.Value).OfType<SyntaxView>().ToList(),
                TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax => ResultFlow.Leaves(node).ToList(),
                _ => [],
            };
            if (given is not null)
            {
                var part = node switch
                {
                    ListExpressionSyntax or VerifyFactSequenceSyntax => _analysis.ResolveBaseType(given)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] } ? element : null,
                    ConstructExpressionSyntax => _analysis.ResolveBaseType(given)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [_, var entry] } ? entry : null,
                    _ => given,
                };
                foreach (var each in parts) _peerSlot[each] = part;
                return;
            }
            // The other parts give a slot only when every one with an own type has the same type.
            var types = new List<(BoundType Type, int Count)>();
            var groupOf = parts.Select(part =>
            {
                if (OwnType(part) is not { } type || MentionsAParameter(type)) return -1;
                var group = types.FindIndex(each => ModuleAnalysis.SameType(each.Type, type));
                if (group < 0) { types.Add((type, 0)); group = types.Count - 1; }
                types[group] = (types[group].Type, types[group].Count + 1);
                return group;
            }).ToList();
            for (var i = 0; i < parts.Count; i++)
            {
                var others = Enumerable.Range(0, types.Count).Where(group => types[group].Count > (group == groupOf[i] ? 1 : 0)).ToList();
                _peerSlot[parts[i]] = others is [var only] ? types[only].Type : null;
            }
        }

        private BoundType? OwnType(SyntaxView part) =>
            typer._unpinnedTypes.TryGetValue(part, out var type) ? type : null;

        /// <summary>The type <paramref name="part"/> brings to a merge. A slot that is not a target, such as a later read
        /// of the <c>let</c>, types a value that is built in place at itself, so that value brings the type its own parts
        /// give it (#1493). A value that a callback or a builder computes takes the slot, in a list and in a generic.</summary>
        private BoundType? EvidenceType(SyntaxView part) => OwnEvidence(part) ?? _typed.TypeOf(part);

        /// <summary><see cref="EvidenceType"/> without the type of the slot: null for a part that takes any type its slot
        /// gives, such as a literal, an empty list or a generic case without a payload.</summary>
        private BoundType? OwnEvidence(SyntaxView part)
        {
            var node = Unwrap(part);
            var typed = _typed.TypeOf(part);
            switch (node)
            {
                case LiteralExpressionSyntax or NoneExpressionSyntax:
                case NameExpressionSyntax or QualifiedNameExpressionSyntax when GenericVariant(node) is not null && !typer.WritesItsInstance(node):
                    return null;
                case var _ when GenericParts(node) is (var module, var declaration, var owner, var parameters, var fields):
                    var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
                    foreach (var (pattern, value) in fields)
                        if (OwnEvidence(value) is { } own)
                            ModuleAnalysis.BindTypeParameters(pattern, own, module, declaration, bindings);
                    return Built(owner, [.. parameters.Select((parameter, i) => bindings.TryGetValue(parameter, out var types)
                        && Joined(types) is { } joined && !MentionsAParameter(joined)
                        ? WithFractions(joined, Argument(typed, i), fields.SelectMany(field => Below(field.Pattern, [parameter], FractionsAtAnInteger(field.Value,
                            _analysis.SubstituteTypeParameters(field.Pattern, module, declaration, new Dictionary<string, BoundType> { [parameter] = joined })))
                            .Select(place => place.RemoveAt(0))))
                        : null)]);
                case ListExpressionSyntax list:
                    return BuiltIn("List", Common(list.Elements, Argument(typed, 0)));
                case SomeExpressionSyntax { Value: { } value }:
                    return BuiltIn("Option", OwnEvidence(value));
                case ConstructExpressionSyntax map when OpenMap(map):
                    return BuiltIn("Map", Common(map.Assignments.Select(entry => entry.Key), Argument(typed, 0)),
                        Common(map.Assignments.Select(entry => entry.Value), Argument(typed, 1)));
                case CallExpressionSyntax { Arguments: [var repeated, _] } repeat when ListBuilders.IsRepeat(repeat):
                    return BuiltIn("List", OwnEvidence(repeated));
                case TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax:
                    return Common(ResultFlow.Leaves(node), typed);
                default:
                    return typed;
            }

            BoundType? Common(IEnumerable<SyntaxView?> values, BoundType? slot)
            {
                var given = values.OfType<SyntaxView>().ToList();
                return Joined(given.Select(OwnEvidence)) is { } joined
                    ? WithFractions(joined, slot, given.SelectMany(value => FractionsAtAnInteger(value, joined))) : null;
            }

            BoundType? Joined(IEnumerable<BoundType?> types)
            {
                var given = types.OfType<BoundType>().ToList();
                return given.Count == 0 ? null
                    : given.Skip(1).Aggregate((BoundType?)given[0], (wider, type) => wider is null ? null : WidestOf(wider, type));
            }

            BoundType? Argument(BoundType? type, int index) =>
                type is null ? null : _analysis.ResolveBaseType(type)?.Base.TypeArguments.ElementAtOrDefault(index);

            // A literal takes the alias beside it, but no alias of Integer holds a fraction. The slot types each such place,
            // a path of type arguments, and the rest of the type stays evidence.
            BoundType? WithFractions(BoundType joined, BoundType? slot, IEnumerable<ImmutableArray<int>> places) =>
                places.Aggregate((BoundType?)joined, (type, place) => type is null ? null : AtPlace(type, slot, place));

            BoundType? AtPlace(BoundType type, BoundType? slot, ImmutableArray<int> place) =>
                place.IsEmpty || type.TypeArguments.Count == 0 ? slot
                    : AtPlace(type.TypeArguments[place[0]], Argument(slot, place[0]), place.RemoveAt(0)) is { } argument
                        ? type with { TypeArguments = [.. type.TypeArguments.Select((own, i) => i == place[0] ? argument : own)] } : null;

            IEnumerable<ImmutableArray<int>> FractionsAtAnInteger(SyntaxView? value, BoundType? type)
            {
                if (value is null || type is null || _analysis.ResolveBaseType(type)?.Base is not { } whole) return [];
                if (NumericLiteralKind(value) is LiteralKind.Decimal) return IsBuiltIn(whole, "Integer") ? [[]] : [];
                var built = Unwrap(value);
                if (GenericParts(built) is (var module, var declaration, _, var parameters, var parts))
                    return parts.SelectMany(part => Below(part.Pattern, parameters, FractionsAtAnInteger(part.Value, _analysis.SubstituteTypeParameters(
                        part.Pattern, module, declaration, ModuleAnalysis.TypeSubstitutions(parameters, whole)))));
                IEnumerable<ImmutableArray<int>> In(int argument, IEnumerable<SyntaxView?> values) =>
                    values.SelectMany(each => FractionsAtAnInteger(each, whole.TypeArguments.ElementAtOrDefault(argument))).Select(place => place.Insert(0, argument));
                return built switch
                {
                    ListExpressionSyntax list => In(0, list.Elements),
                    SomeExpressionSyntax some => In(0, [some.Value]),
                    ConstructExpressionSyntax map when OpenMap(map) =>
                        In(0, map.Assignments.Select(entry => entry.Key)).Concat(In(1, map.Assignments.Select(entry => entry.Value))),
                    CallExpressionSyntax { Arguments: [var repeated, _] } repeat when ListBuilders.IsRepeat(repeat) => In(0, [repeated]),
                    TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax =>
                        ResultFlow.Leaves(built).SelectMany(leaf => FractionsAtAnInteger(leaf, type)),
                    _ => [],
                };
            }

            // The places of a part's type that lie in a type parameter: its index, then the path in its argument.
            static IEnumerable<ImmutableArray<int>> Below(BoundType pattern, IReadOnlyList<string> parameters, IEnumerable<ImmutableArray<int>> places)
            {
                foreach (var place in places)
                {
                    var (at, rest) = (pattern, place);
                    while (at.Identity is not BoundTypeIdentity.TypeParameter && !rest.IsEmpty && rest[0] < at.TypeArguments.Count)
                        (at, rest) = (at.TypeArguments[rest[0]], rest.RemoveAt(0));
                    if (at.Identity is BoundTypeIdentity.TypeParameter own && parameters.ToList().IndexOf(own.Name) is >= 0 and var index)
                        yield return rest.Insert(0, index);
                }
            }

            BoundType? BuiltIn(string name, params BoundType?[] arguments) =>
                arguments.OfType<BoundType>().FirstOrDefault() is { } any
                && _analysis.BuiltInType(name, [.. arguments.Select(argument => argument ?? any)], node.Location) is { } type
                    ? Built(type, arguments) : null;

            // A parameter that no part gives, such as the other side of an `Either`, keeps what the slot gives it.
            BoundType? Built(BoundType type, BoundType?[] arguments)
            {
                if (arguments.All(argument => argument is null)) return null;
                var given = typed is null ? null : _analysis.ResolveBaseType(typed)?.Base;
                var filled = arguments.Select((argument, i) =>
                    argument ?? (given?.TypeArguments.Count == arguments.Length ? given.TypeArguments[i] : null)).OfType<BoundType>().ToList();
                return filled.Count == arguments.Length ? _analysis.Relocate(type with { TypeArguments = [.. filled] }, node.Location) : null;
            }
        }

        /// <summary>The type that holds a value of each type, whatever slot it lands in: an alias widens to the one it is
        /// declared from, or to the base that both share. Null when no type holds both.</summary>
        private BoundType? WidestOf(BoundType left, BoundType right)
        {
            if (ModuleAnalysis.SameType(left, right) || _analysis.AliasChainContains(right, left)) return left;
            if (_analysis.AliasChainContains(left, right)) return right;
            if (_analysis.ResolveBaseType(left)?.Base is not { } leftBase || _analysis.ResolveBaseType(right)?.Base is not { } rightBase) return null;
            if (leftBase.TypeArguments.Count == 0 || !Equals(leftBase.Identity, rightBase.Identity) || leftBase.TypeArguments.Count != rightBase.TypeArguments.Count)
                return ConversionLattice.CommonType([leftBase, rightBase], _analysis) ?? NumericJoin(leftBase, rightBase, left.Location);
            var arguments = leftBase.TypeArguments.Zip(rightBase.TypeArguments, WidestOf).OfType<BoundType>().ToList();
            return arguments.Count == leftBase.TypeArguments.Count ? leftBase with { TypeArguments = [.. arguments] } : null;
        }

        /// <summary>Whether <paramref name="node"/> is <paramref name="part"/> or one of the <see cref="SlotParts"/> that give
        /// it its type.</summary>
        private bool BringsEvidence(SyntaxView part, SyntaxView node) =>
            part.Equals(node) || Unwrap(part) is var held
                && (held.Equals(node) || SlotParts(held).Any(each => BringsEvidence(each, node)));

        /// <summary>The generic declaration that <paramref name="node"/> builds without a written instance, and each part
        /// beside the type its declaration gives it.</summary>
        private (string Module, string Declaration, BoundType Owner, IReadOnlyList<string> Parameters,
            IReadOnlyList<(BoundType Pattern, SyntaxView Value)> Parts)? GenericParts(SyntaxView node)
        {
            if (GenericFields(node) is { } fields)
                return (fields.Module, fields.Declaration, fields.Owner, fields.Parameters, [.. fields.Fields.Select(field => (field.Pattern, field.Value))]);
            if (node is not CallExpressionSyntax call || typer.WritesItsInstance(call.Target) || GenericVariant(call) is not { } variant
                || GenericPayloadOf(variant) is not { } payload
                || _analysis.GenericUnionOf(variant.Owner) is not (var module, var union, var parameters))
                return null;
            var parts = new List<(BoundType Pattern, SyntaxView Value)>();
            foreach (var (argument, field) in call.Arguments.Zip(payload, (argument, field) => (argument, field)))
                if (_analysis.BindType(field.Type) is { } pattern)
                    parts.Add((pattern, argument));
            return (module, union, _analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner, parameters, parts);
        }

        public void KeepUnpinnedTypes()
        {
            if (typer._contextFreeMerges.Count == 0) return;
            void Keep(SyntaxView node)
            {
                typer._unpinnedTypes[node] = _typed.TypeOf(node);
                foreach (var child in SyntaxWalk.Children(node)) Keep(child);
            }
            foreach (var let in _unfinishedLets)
                if (let.Value is { } val) Keep(val);
        }

        private bool HoldsARefusedConstruction(SyntaxView value, bool throughMaps = true) =>
            typer._contextFreeMerges.Count > 0
            && (typer._contextFreeMerges.Contains(value) && GenericFields(value) is not null
                || (throughMaps || value is not ConstructExpressionSyntax map || !OpenMap(map))
                && SyntaxWalk.Children(value).Any(child => HoldsARefusedConstruction(child, throughMaps)));

        private bool RefuseSiblingMerge(SyntaxView node)
        {
            IEnumerable<IEnumerable<SyntaxView>> groups = node switch
            {
                TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax => [ResultFlow.Leaves(node)],
                LambdaExpressionSyntax { BlockBody: { } block } lambda when !_lambdaResults.ContainsKey(lambda) =>
                    [SyntaxBlockReturn.LambdaResults(block)],
                ListExpressionSyntax list => [list.Elements],
                VerifyFactSequenceSyntax seq => [seq.Elements],
                ConstructExpressionSyntax map when OpenMap(map) =>
                    [map.Assignments.Select(entry => entry.Key).OfType<SyntaxView>(), map.Assignments.Select(entry => entry.Value).OfType<SyntaxView>()],
                CallExpressionSyntax { Target: { } foldTarget, Arguments: [var seed, LambdaExpressionSyntax { Parameters.Count: 2, Body: { } stepBody }] }
                    when CalledMember(foldTarget) == "fold" =>
                        // A step result at the slot of the seed, such as the accumulator, brings nothing of its own.
                        [[seed, .. SyntaxBlockReturn.LambdaResults(stepBody).OfType<SyntaxView>().SelectMany(ResultFlow.Leaves)
                            .Where(result => _typed.TypeOf(seed) is not { } slot || EvidenceType(result) is not { } own || !ModuleAnalysis.SameType(own, slot))]],
                _ => [],
            };
            var refused = false;
            foreach (var group in groups)
            {
                var results = group.SelectMany(ResultFlow.Leaves)
                    .Select(result => (Leaf: result, Type: EvidenceType(result)))
                    .Where(result => result.Type is not null).Select(result => (result.Leaf, result.Type!)).ToList();
                if (SiblingJoin(results, _analysis) is not { } refusal)
                    continue;
                WithdrawSlotRefusalsWithin([refusal.Earlier, refusal.Other], refusal.Pair);
                // The refusal says more than a hole that only follows it, or that asks for a type.
                if (_holes.FindIndex(hole => hole.Code == DiagnosticCodes.TypeNotInferred && hole.Node.Equals(refusal.Other)) is >= 0 and var untyped)
                    Retract(untyped, untyped + 1);
                Hole(refusal.Other, SiblingJoinMessage(refusal.Pair), DiagnosticCodes.DistinctAliasMixing);
                _mergeRefusals.Add(refusal.Other);
                if (!refused)
                    _typed.RecordJoin(node, new BranchJoin(false, null, false, results) { RefusedSiblings = true },
                        new BranchDisagreement(node, refusal.Other, refusal.Pair.Value, refusal.Pair.Slot,
                            ConversionLattice.Judge(refusal.Pair.Value, refusal.Pair.Slot, _analysis)));
                refused = true;
            }
            if (refused) Hole(node, null);
            return refused;
        }


        private void Children(SyntaxView node, ImmutableDictionary<string, Symbol> env, BoundType? type, BoundType? expected)
        {
            switch (node)
            {
                case NameExpressionSyntax or QualifiedNameExpressionSyntax or LiteralExpressionSyntax or NoneExpressionSyntax
                    or ItExpressionSyntax or NamePatternSyntax or CasePatternSyntax or LiteralPatternSyntax
                    or NonePatternSyntax or WildcardPatternSyntax:
                    return;
                case CallExpressionSyntax call:
                    CallChildren(call, env, expected);
                    return;
                case MemberAccessExpressionSyntax { Object: { } memberObj } member:
                    if (member.MemberName is not ("Value" or "Text")) typer._wantsPayload.Add(memberObj);
                    Value(memberObj, env, null);
                    return;
                case MemberAccessPatternSyntax { Object: { } memberObj } member:
                    if (member.MemberName is not ("Value" or "Text")) typer._wantsPayload.Add(memberObj);
                    Value(memberObj, env, null);
                    return;
                case FieldAssignmentSyntax { Path: [var name], Value: { } fieldVal }:
                    Value(fieldVal, env,
                        expected ?? (Capabilities.DeclaredType(name) is { } capability ? _analysis.BindType(capability) : null));
                    return;
                case BinaryExpressionSyntax { Operator: { } binOp, Left: { } binLeft, Right: { } binRight } binary:
                    BinaryChildren(binary, binOp, binLeft, binRight, env);
                    return;
                case BinaryPatternSyntax { Operator: { } patOp, Left: { } patLeft, Right: { } patRight } binaryPat:
                    BinaryChildren(binaryPat, patOp, patLeft, patRight, env);
                    return;
                case FieldComparisonExpectationSyntax { Operator: { } cmpOp, Right: { } cmpRight } cmp:
                    FieldComparisonChildren(cmp, cmpOp, cmpRight, env);
                    return;
                case UnaryExpressionSyntax { Operand: { } unaryOp } unary:
                    typer._wantsPayload.Add(unaryOp);
                    Value(unaryOp, env,
                        unary.Operator is "not" or "!" ? Condition(unaryOp, $"the operand of `{unary.Operator}`") : null);
                    return;
                case UnaryPatternSyntax { FoldedSignedLiteral: not null }:
                    return;
                case UnaryPatternSyntax { Operand: { } unaryPatOp } unaryPat:
                    typer._wantsPayload.Add(unaryPatOp);
                    Value(unaryPatOp, env,
                        unaryPat.Operator is "not" or "!" ? Condition(unaryPatOp, $"the operand of `{unaryPat.Operator}`") : null);
                    return;
                case TernaryExpressionSyntax conditional:
                    ConditionalChildren(conditional, env, expected);
                    return;
                case IndexExpressionSyntax index:
                    if (index.Collection is { } collection) Value(collection, env, null);
                    if (index.Index is { } indexExpr) Value(indexExpr, env, null);
                    return;
                case SetExpressionSyntax set:
                    _typed.RecordType(set.Type, _analysis.BindType(set.Type));
                    var setElement = Argument(type ?? _typed.TypeOf(set.Type), "Set", 0, 1);
                    foreach (var item in set.Elements)
                        Value(item, env, setElement);
                    return;
                case ListExpressionSyntax list:
                    ListChildren(list, list.Elements, env, expected);
                    return;
                case ListPatternSyntax listPat:
                    ListChildren(listPat, listPat.Elements, env, expected);
                    return;
                case VerifyFactSequenceSyntax seq:
                    ListChildren(seq, seq.Elements, env, expected);
                    return;
                case SomeExpressionSyntax { Value: { } someVal }:
                    Value(someVal, env, Argument(expected, "Option", 0, 1));
                    return;
                case SomePatternSyntax { Value: { } somePatVal }:
                    Value(somePatVal, env, Argument(expected, "Option", 0, 1));
                    return;
                case RoundedExpressionSyntax rounded:
                    if (rounded.Operand is { } roundedOp) Value(roundedOp, env, null);
                    if (rounded.Increment is { } increment) Value(increment, env, null);
                    return;
                case WithExpressionSyntax with:
                    WithChildren(with, env, expected);
                    return;
                case ConstructExpressionSyntax construct:
                    Construct(construct, env, type);
                    return;
                case LambdaExpressionSyntax lambda:
                    Lambda(lambda, env);
                    return;
                case MatchExpressionSyntax match:
                    Match(match, env, expected);
                    return;
                case TableExpressionSyntax table:
                    Table(table, env, expected);
                    return;
                default:
                    foreach (var child in SyntaxWalk.Children(node))
                        Value(child, env, null);
                    return;
            }
        }

        private void CallChildren(CallExpressionSyntax call, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (call.Target is not { } callTarget)
            {
                foreach (var arg in call.Arguments) Value(arg, env, null);
                return;
            }
            _callTargets.Add(callTarget);
            if (typer._transitionHeads.TryGetValue(call, out var transition) && callTarget is NameExpressionSyntax entry)
            {
                if (RowHead(call, entry, transition, env)) return;
                if (transition is { Generic: not null, Called.Refusal: not null })
                {
                    // No overload gives an instance of the host here, so its values take no slot.
                    if (transition.Expected?.EqualityValue is { } unpinned) typer._unpinnedRowValues.Add(unpinned);
                    foreach (var argument in call.Arguments)
                    {
                        typer._unpinnedRowValues.Add(argument);
                        Value(argument, env, null);
                    }
                }
                else
                {
                    Arguments(call, callTarget, env, expected);
                }
                if (transition.Called.Refusal is var (code, message) && !HoleBeneath(call))
                    Hole(entry, message, code);
                return;
            }
            else
                Callee(call, callTarget, env, expected);
            if (_typed.SymbolOf(callTarget) is Symbol.Declaration called)
                _typed.RecordSymbol(call, called);
            Arguments(call, callTarget, env, expected);
        }

        private void Arguments(
            CallExpressionSyntax call, SyntaxView callTarget, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var slots = CallSlots(call, expected);
            var intrinsic = IntrinsicMember(callTarget);
            BeforeArguments(call, callTarget, intrinsic, env, expected);
            var alias = _analysis.AliasCall(callTarget, _current?.Binders);
            var callbackOf = CallbackContract(intrinsic, call.Arguments.Count);
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                var takesCallback = callbackOf?.CallbackArgumentIndex == i;
                var slot = ArgumentSlot(call, callTarget, i, slots, intrinsic, callbackOf, env, expected);
                var argument = call.Arguments[i] is FieldAssignmentSyntax && !_typed.CallInputs(call).IsEmpty
                    ? call.ArgumentValue(i) : call.Arguments[i];
                var written = alias is not null || CalledFunction(call) is not null
                    || _typed.SymbolOf(callTarget) is Symbol.Variant variant && WritesASlot(GenericPayloadOf(variant)?.ElementAtOrDefault(i));
                ValueAt(written, argument, env, slot, i == 0 ? alias?.AliasType : null);
                if (takesCallback && argument is not LambdaExpressionSyntax && !HoleBeneath(argument)
                    && _typed.TypeOf(argument) is { } value)
                    Hole(argument, CallbackRefusal(callbackOf!, $"this argument {MapEntry.TypeClause(value)}", null),
                        DiagnosticCodes.IntrinsicCallTypeMismatch);
            }
        }

        /// <summary>The list type of the slot, when <paramref name="node"/> adds an item to a list written at that slot:
        /// the receiver converts to the slot, so the item is judged there too.</summary>
        private BoundType? ListBuiltAt(SyntaxView node, BoundType? slot) =>
            ListBuilders.AddedTo(node) is { Receiver: var receiver }
            && Argument(slot, "List", 0, 1) is not null
            && _typed.TypeOf(receiver) is { } type
            && _analysis.ResolveBaseType(slot!) is { Base: var list }
            && ConversionLattice.StoredLands(type, list, _analysis)
                ? list
                : null;

        /// <summary>Records the entry that a row's head names. True when the row took its own arguments.</summary>
        private bool RowHead(CallExpressionSyntax call, NameExpressionSyntax entry, TransitionHead transition, ImmutableDictionary<string, Symbol> env)
        {
            // A row's head names an entry of its block (#743, D15).
            var named = transition.Entries.Contains(transition.Entry, StringComparer.Ordinal);
            if (named && transition.Generic is { } generic && transition.Called.Refusal is null)
            {
                _typed.RecordSymbol(entry, new Symbol.Transition(transition.Owner, transition.Entry, transition.Called.Index));
                GenericRow(call, transition, generic, env);
                return true;
            }
            if (named)
                _typed.RecordSymbol(entry, new Symbol.Transition(transition.Owner, transition.Entry, transition.Called.Index));
            else
            {
                Hole(entry, $"`{transition.Entry}` names no transition of "
                    + $"`{transition.Owner?.Name.Format() ?? "its block"}`; the block declares "
                    + (transition.Entries.Count == 0
                        ? "none"
                        : string.Join(", ", transition.Entries.Select(name => $"`{name}`"))));
                if (transition.Generic is not null && transition.Expected?.EqualityValue is { } unpinned)
                    typer._unpinnedRowValues.Add(unpinned);
            }
            return false;
        }

        private void BeforeArguments(
            CallExpressionSyntax call, SyntaxView callTarget, (string Name, BoundType? Receiver)? intrinsic,
            ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (_inherited.Contains(call) && !typer.WritesItsInstance(callTarget) && GenericVariant(call) is { } inheritedVariant
                && GenericPayloadOf(inheritedVariant) is { } inheritedPayload)
                for (var i = 0; i < call.Arguments.Count && i < inheritedPayload.Count; i++)
                    if (_analysis.BindType(inheritedPayload[i].Type) is { } declaredPayload && MentionsTypeParameter(declaredPayload))
                        Inherit(call.Arguments[i]);
            if (CalledMember(callTarget) is "add" or "set" && KeepsElement(call)
                && DeclaredCallReceiver(callTarget, env) == false
                && !(expected is not null && !_inherited.Contains(call)
                     && (ListBuiltAt(call, expected) is not null
                         || IntrinsicMember(callTarget)?.Receiver is { } receiverType
                            && ModuleAnalysis.SameType(receiverType, expected))))
                foreach (var item in call.Arguments) Inherit(item);
            if (CalledFunction(call) is not null)
                for (var i = 0; i < call.Arguments.Count; i++)
                    _functionArguments.Add(call.ArgumentValue(i));
            // The receiver of a dotted name is no node of its own, so the call reports the one that has no type.
            if (intrinsic is { Receiver: null, Name: var operated } && IntrinsicMemberCalls.IsReserved(operated)
                && callTarget is QualifiedNameExpressionSyntax dotted && !typer._rejectionTargets.Contains(dotted)
                && !ValueHead(dotted.Parts, env, _current))
            {
                var refusal = typer.CaseMemberRefusal(dotted);
                Hole(dotted, refusal is null
                    ? $"the type of `{string.Join(".", dotted.Parts.Take(dotted.Parts.Count - 1))}` cannot be inferred here"
                    : refusal.Value.Message);
                if (refusal?.Lacks is { } lacks)
                    _typed.RecordCaseMemberLack(dotted.Location, lacks);
            }
            if (callTarget is MemberAccessExpressionSyntax { Object: { } dependency } && HoleBeneath(dependency)
                && _typed.HasSiblingRefusalBelow(dependency, _analysis))
            {
                foreach (var lambda in call.Arguments.OfType<LambdaExpressionSyntax>()) _followers.Add(lambda.Node);
                if (CalledMember(callTarget) is "add" or "set")
                    foreach (var item in call.Arguments) _followers.Add(item.Node);
            }
            if (callTarget is MemberAccessExpressionSyntax { Object: { } untyped } && _untyped.Contains(untyped.Node))
                foreach (var lambda in call.Arguments.OfType<LambdaExpressionSyntax>())
                    _untyped.Add(lambda.Node);
            if (intrinsic is { Receiver: { } receiver })
            {
                _typed.RecordReceiver(call, ListBuiltAt(call, expected) ?? receiver);
                _typed.RecordJudgedReceiver(call, _belowPeerSlot && ListBuilders.AddedTo(call) is not null ? receiver : null);
                if (typer.ReceiverFunction(call, intrinsic.Value.Name) is { } applied)
                {
                    _typed.RecordReceiverFunction(call, applied);
                    foreach (var argument in call.Arguments) _functionArguments.Add(argument);
                }
            }
        }

        /// <summary>The slot of argument <paramref name="i"/>. A callback's parameters and result are hinted first.</summary>
        private BoundType? ArgumentSlot(
            CallExpressionSyntax call, SyntaxView callTarget, int i, List<BoundType?>? slots, (string Name, BoundType? Receiver)? intrinsic,
            CollectionOperationContract? callbackOf, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var seedIndex = intrinsic is { Name: "fold" } && call.Arguments.Count == 2 ? 0 : -1;
            // The slot of a field of a generic construction can be an open type parameter, which waits for the fold's own type.
            if (seedIndex == 0 && expected is not null && MentionsTypeParameter(expected)) expected = null;
            var takesCallback = callbackOf?.CallbackArgumentIndex == i;
            if (i == seedIndex + 1 && seedIndex >= 0 && call.Arguments[i] is LambdaExpressionSyntax seeded
                && _typed.TypeOf(call.Arguments[seedIndex]) is null
                && _typed.HasSiblingRefusalBelow(call.Arguments[seedIndex], _analysis))
                _followers.Add(seeded.Node);
            if (i == seedIndex + 1 && seedIndex >= 0 && call.Arguments[i] is LambdaExpressionSyntax { Parameters.Count: 2 } step)
            {
                if (FoldAccumulator(call, call.Arguments[seedIndex], expected, intrinsic?.Receiver) is { } accumulator)
                {
                    _lambdaHints[(step, 0)] = accumulator;
                    _foldAccumulators[call] = accumulator;
                    // A later walk can give the call a slot, and the seed that takes it moves the accumulator there.
                    if (!_lambdaResults.TryGetValue(step, out var earlier) || !ModuleAnalysis.SameType(earlier, accumulator))
                    {
                        _lambdaResults[step] = accumulator;
                        if (step.Body is { } stepBody)
                        {
                            typer.Source(stepBody, "the seed of 'fold'");
                            if (expected is null || _inherited.Contains(call)) Inherit(stepBody);
                        }
                    }
                }
                if (!_lambdaHints.ContainsKey((step, 1))
                    && intrinsic is { Receiver: { } foldReceiver }
                    && IntrinsicCallSignatures.CollectionOperation("fold") is { } foldContract
                    && IntrinsicCallSignatures.ResolveCollectionReceiver(foldContract, foldReceiver, _analysis)?.Element is { } foldElement)
                    _lambdaHints[(step, 1)] = foldElement;
            }
            // A `map` callback's result is an element of the slot.
            if (intrinsic is { Name: var mapped } && call.Arguments[i] is LambdaExpressionSyntax mapper
                && IntrinsicCallSignatures.CollectionOperation(mapped) is { ResultKind: CollectionResultKind.LambdaList }
                && Argument(expected, "List", 0, 1) is { } produced)
            {
                _lambdaResults[mapper] = produced;
                _selectorSlots[call] = new(produced, CollectionResultKind.LambdaList);
            }
            if (intrinsic is { Name: var walked, Receiver: { } walkedReceiver }
                && call.Arguments[i] is LambdaExpressionSyntax walker && !_lambdaHints.ContainsKey((walker, 0))
                && IntrinsicCallSignatures.CollectionOperation(walked) is
                    { CallbackKind: CollectionCallbackKind.Element, CallbackArgumentIndex: var callbackAt } walkContract
                && callbackAt == i
                && IntrinsicCallSignatures.ResolveCollectionReceiver(walkContract, walkedReceiver, _analysis)?.Element is { } walkedElement)
                _lambdaHints[(walker, 0)] = walkedElement;
            if (intrinsic is { Name: "groupBy", Receiver: { } items } && i == 0
                && call.Arguments[i] is LambdaExpressionSyntax selector
                && Argument(expected, "Map", 0, 2) is { } key
                && _analysis.ResolveBaseType(items)?.Base is { } grouped)
            {
                _lambdaResults[selector] = key;
                _selectorSlots[call] = new(key, CollectionResultKind.Groups, grouped);
            }
            if (intrinsic is { Name: "zip", Receiver: { } left } && i == 1
                && call.Arguments is [var right, LambdaExpressionSyntax pair])
            {
                if (Argument(left, "List", 0, 1) is { } first)
                    _lambdaHints[(pair, 0)] = first;
                if (Argument(_typed.TypeOf(right), "List", 0, 1) is { } second)
                    _lambdaHints[(pair, 1)] = second;
                if (Argument(Argument(expected, "Option", 0, 1), "List", 0, 1) is { } result)
                {
                    _lambdaResults[pair] = result;
                    _selectorSlots[call] = new(result, CollectionResultKind.Zipped);
                }
            }
            // `reduce`'s accumulator and elements share the receiver's element type.
            if (intrinsic is { Name: "reduce" } reduce
                && call.Arguments is [LambdaExpressionSyntax { Parameters.Count: 2 } combine]
                && ReducedElement(reduce.Receiver, combine) is { } element)
            {
                _lambdaHints[(combine, 0)] = element;
                if (!_lambdaHints.ContainsKey((combine, 1)))
                    _lambdaHints[(combine, 1)] = element;
                if (!_lambdaResults.ContainsKey(combine))
                {
                    _lambdaResults[combine] = element;
                    if (combine.Body is { } combineBody)
                    {
                        typer.Source(combineBody, "the element type of 'reduce'");
                        if (expected is null || _inherited.Contains(call)) Inherit(combineBody);
                    }
                }
            }
            var slot = slots is not null && i < slots.Count ? slots[i] : null;
            if (i == seedIndex && slot is null)
            {
                slot = FoldAccumulator(call, call.Arguments[seedIndex], expected, intrinsic?.Receiver)
                    ?? expected ?? _analysis.FoldSlotOf(call);
                if (slot is not null && !SlotBuiltSeed(call.Arguments[i]) && _analysis.FoldSlotOf(call) is null)
                    slot = ConversionLattice.UnaliasedType(slot, _analysis);
            }
            if (i == seedIndex && !NumericNarrowingAnalyzer.SeedTakesTheSlot(call.Arguments[i]))
                _typed.RecordOwnTypeSeed(call.Arguments[i]);
            if (call.Arguments[i] is LambdaExpressionSyntax passed)
            {
                if (takesCallback && passed.Parameters.Count != callbackOf!.CallbackArity)
                    _refusedCallbacks[passed] = $"`{callbackOf.Name}` calls its callback with {callbackOf.CallbackArity} "
                        + (callbackOf.CallbackArity == 1 ? "value" : "values")
                        + $", and this lambda takes {passed.Parameters.Count}; write `{callbackOf.CallbackHead} => ...`";
                else if (!takesCallback && TakesValues(call, callTarget, intrinsic))
                    RefuseCallback(passed, callTarget);
            }
            else if (takesCallback && NamedFunction(call.Arguments[i], env) is { } function)
                Hole(call.Arguments[i], CallbackRefusal(callbackOf!, $"`{function}` is a function",
                    callbackOf!.CallbackArity == 1 ? $"x => {function}(x)" : null), DiagnosticCodes.IntrinsicCallTypeMismatch);
            if (call.Arguments[i] is LambdaExpressionSyntax callback && intrinsic is { Name: var operation }
                && IntrinsicCallSignatures.CollectionOperation(operation) is { } contract
                && DeclaredCallReceiver(callTarget, env) is { } sourceDeclared)
            {
                if (contract.CallbackKind == CollectionCallbackKind.Element && contract.CallbackArgumentIndex == i)
                    Parameterised(callback, 0, sourceDeclared);
                else if (contract.CallbackKind == CollectionCallbackKind.Fold && i == seedIndex + 1 && seedIndex >= 0)
                {
                    Parameterised(callback, 0, DeclaredReceiver(call.Arguments[seedIndex], env)
                        || expected is not null && !_inherited.Contains(call));
                    Parameterised(callback, 1, sourceDeclared);
                }
                else if (contract.CallbackKind == CollectionCallbackKind.Zip)
                {
                    Parameterised(callback, 0, sourceDeclared);
                    Parameterised(callback, 1, DeclaredReceiver(call.Arguments[0], env));
                }
                else if (contract.CallbackKind == CollectionCallbackKind.Reduce)
                {
                    Parameterised(callback, 0, sourceDeclared);
                    Parameterised(callback, 1, sourceDeclared);
                }
            }
            return slot;
        }

        private void FieldComparisonChildren(
            FieldComparisonExpectationSyntax cmp, string cmpOp, SyntaxView cmpRight, ImmutableDictionary<string, Symbol> env)
        {
            typer._rowSlots.Add(cmpRight);
            typer._wantsPayload.Add(cmpRight);
            _typed.RecordOperand(cmpRight);
            var fieldType = EnclosingFieldType(cmp);
            var equality = cmpOp is "==" or "!=";
            var takes = HoleShaped(cmpRight)
                || equality && TakesItsSlot(cmpRight, env)
                || LiteralShaped(cmpRight) && NumericLiteralKind(cmpRight) is null
                    && !WholeNumberConstants.TryLiteral(cmpRight, out _);
            Value(cmpRight, env, takes ? fieldType : null);
            if (FieldExpectationSyntax.ItemOf(cmp)?.Path is { Count: > 0 } fieldPath
                && string.Join(".", fieldPath) is var path
                && string.Equals(path, SubjectPathOf(cmpRight, env), StringComparison.Ordinal))
                Hole(cmp,
                    $"`{cmpOp}` compares the member `{path}` of the result with itself, so the row "
                    + "holds or fails whatever the result is; compare it with a value",
                    DiagnosticCodes.SelfComparison);
        }

        private void ConditionalChildren(
            TernaryExpressionSyntax conditional, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (conditional.Condition is { } cond)
                Value(cond, env, Condition(cond, "a `? :` condition"));
            if (conditional.ThenBranch is not { } thenBranch || conditional.ElseBranch is not { } elseBranch)
            {
                if (conditional.ThenBranch is { } onlyThen) Value(onlyThen, env, expected);
                if (conditional.ElseBranch is { } onlyElse) Value(onlyElse, env, expected);
                return;
            }
            var mark = _holes.Count;
            BoundType? then, otherwise;
            int middle;
            var elseFirst = expected is null && HoleShaped(thenBranch) && !HoleShaped(elseBranch);
            if (elseFirst)
            {
                otherwise = Value(elseBranch, env, null);
                middle = _holes.Count;
                then = EmptyResult(thenBranch, conditional, env, otherwise);
            }
            else
            {
                then = Value(thenBranch, env, expected);
                middle = _holes.Count;
                otherwise = expected is null && HoleShaped(elseBranch)
                    ? EmptyResult(elseBranch, conditional, env, then)
                    : Value(elseBranch, env, expected);
            }
            if (then is null || otherwise is null)
                RetryAtJoin([(thenBranch, env, mark, _holes.Count), (elseBranch, env, mark, mark)],
                    [thenBranch, elseBranch], conditional, expected);
            else
                MapsAtJoin(elseFirst
                        ? [(elseBranch, env, mark, middle), (thenBranch, env, middle, _holes.Count)]
                        : [(thenBranch, env, mark, middle), (elseBranch, env, middle, _holes.Count)],
                    conditional, expected);
        }

        private void WithChildren(WithExpressionSyntax with, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            // The copy has the type of its record, so the slot takes the copy and not the record it copies. Only a record
            // that the slot types takes it, and an alias at the slot has no fields to copy.
            var recordSlot = expected is null ? null : _analysis.ResolveBaseType(expected)?.Base ?? expected;
            if (recordSlot is not null
                && (_analysis.ResolvedDeclarationOf(recordSlot) is { IsRecord: false }
                    || with.Base is { } copied && !IsTypedByItsSlot(copied, recordSlot)))
                recordSlot = null;
            // An earlier walk without the slot gave the record its own type.
            if (recordSlot is not null && with.Base is { } rebuilt)
            {
                _typed.ForgetTransient(with);
                _typed.ForgetTransient(Unwrap(rebuilt));
            }
            var baseType = with.Base is { } withBase ? Value(withBase, env, recordSlot) : null;
            foreach (var assignment in with.Assignments)
                Assignment(assignment, env, baseType);
        }

        /// <summary>True when the record that <paramref name="value"/> gives has its type from <paramref name="slot"/>: it is
        /// built here without type arguments, or its branches share no type. A fold keeps the type of an earlier walk.</summary>
        private bool IsTypedByItsSlot(SyntaxView value, BoundType slot) =>
            ResultFlow.Branches(value) && Peek(value) is null
            || ResultFlow.Leaves(value).Any(leaf => Unwrap(leaf) switch
            {
                ConstructExpressionSyntax construct => construct.Type is not { TypeArgs.Count: > 0 },
                WithExpressionSyntax { Base: { } inner } => IsTypedByItsSlot(inner, slot),
                CallExpressionSyntax { Target: { } target, Arguments: [var seed, LambdaExpressionSyntax] } fold =>
                    CalledMember(target) == "fold" && IsTypedByItsSlot(seed, slot)
                    && (_typed.TypeOf(fold) is not { } earlier || ModuleAnalysis.SameType(earlier, slot)),
                _ => false,
            });

        private void BinaryChildren(SyntaxView binary, string op, SyntaxView leftNode, SyntaxView rightNode, ImmutableDictionary<string, Symbol> env)
        {
            typer._rowSlots.Add(leftNode);
            typer._rowSlots.Add(rightNode);
            typer._wantsPayload.Add(leftNode);
            typer._wantsPayload.Add(rightNode);
            _typed.RecordOperand(leftNode);
            _typed.RecordOperand(rightNode);
            if (op is "&&" or "||")
            {
                var operand = $"an operand of `{op}`";
                Value(leftNode, env, Condition(leftNode, operand));
                Value(rightNode, env, Condition(rightNode, operand));
                return;
            }
            if (op is "==" or "!=" && (HoleShaped(leftNode) || HoleShaped(rightNode))
                && ConstantListJoin.Join(leftNode, rightNode, ConstantType, _analysis) is { } joined)
            {
                Value(leftNode, env, joined);
                Value(rightNode, env, joined);
                return;
            }
            var equality = op is "==" or "!=";
            var comparison = equality || op is "<" or "<=" or ">" or ">=";
            if (comparison)
                KeepsOptionBeside(leftNode, rightNode);
            bool Takes(SyntaxView operand) => HoleShaped(operand)
                || equality && TakesItsSlot(operand, env)
                || comparison && LiteralShaped(operand) && NumericLiteralKind(operand) is null
                    && !WholeNumberConstants.TryLiteral(operand, out _);
            // A hole takes before a literal: `None < Some(2)`.
            if (Takes(leftNode)
                && (!Takes(rightNode) || HoleShaped(leftNode) && !HoleShaped(rightNode)))
            {
                ComparedAt(leftNode, Value(rightNode, env, null));
            }
            else
            {
                var left = Value(leftNode, env, null);
                ComparedAt(rightNode, Takes(rightNode) && (!Takes(leftNode) || HoleShaped(rightNode)) ? left : null);
            }
            // The other operand is no target, so a variant that holds a sibling keeps its own type for the comparison.
            void ComparedAt(SyntaxView operand, BoundType? other)
            {
                if (equality && other is not null && !HoleShaped(operand)) Inherit(operand);
                Value(operand, env, other);
                if (!equality || other is null || EvidenceType(Started(operand)) is not { } own
                    || ConversionLattice.AllSiblings(own, other, _analysis) is not { Count: > 0 } pairs)
                    return;
                foreach (var pair in pairs)
                    WithdrawSlotRefusalsWithin([operand], pair);
                _typed.RecordType(operand, own);
            }
            // Without a target, a fold has the type of its seed.
            static SyntaxView Started(SyntaxView operand) => Unwrap(operand) is CallExpressionSyntax
                { Target: { } target, Arguments: [var seed, LambdaExpressionSyntax] } && CalledMember(target) == "fold" ? Started(seed) : operand;
            if (comparison && SubjectPathOf(leftNode, env) is { } path
                && string.Equals(path, SubjectPathOf(rightNode, env), StringComparison.Ordinal))
                Hole(binary,
                    $"`{op}` compares the member `{path}` of the result with itself, so the row "
                    + "holds or fails whatever the result is; compare it with a value",
                    DiagnosticCodes.SelfComparison);
        }

        private void ListChildren(SyntaxView list, IReadOnlyList<SyntaxView> elements, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var element = Argument(expected, "List", 0, 1)
                ?? (expected is not null && IsBuiltIn(expected, "Bytes") ? _analysis.BuiltInType("Integer", list.Location) : null);
            foreach (var item in elements.Where(item => element is not null || !HoleShaped(item)))
                Value(item, env, element);
            if (element is not null || !elements.Any(HoleShaped)) return;
            var typed = elements.Where(item => !HoleShaped(item)).ToList();
            var judged = JoinTypeOf(elements);
            var known = judged is not null && Results(typed, list, judged) is null
                ? null
                : Results(typed, list);
            foreach (var item in elements.Where(HoleShaped))
            {
                if (known is null && LandsAtJoin(judged, item)) Hole(item, null);
                else Value(item, env, known);
            }
        }

        private BoundType? EmptyListAtItsContract(MemberAccessExpressionSyntax member) =>
            member.Object is { } obj && member.MemberName is { } memberName
            && ListBuilders.AlwaysEmpty(obj)
            && IntrinsicCallSignatures.Named(memberName)
                .Any(signature => signature.ReceiverKind == IntrinsicReceiverKind.StringList)
                ? typer._analysis.BuiltInType(
                    "List", [typer._analysis.BuiltInType("String", member.Location)], member.Location)
                : null;

        private void Callee(
            CallExpressionSyntax call, SyntaxView target, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            switch (target)
            {
                case ItExpressionSyntax subject when rowOwner is { Name: { } ownerName }:
                    SubjectCallee(subject, ownerName, env);
                    return;
                case NameExpressionSyntax or QualifiedNameExpressionSyntax:
                    NamedCallee(call, target, env, expected);
                    return;
                case MemberAccessExpressionSyntax { Object: not null, MemberName: not null } member:
                    MemberCallee(call, member, env, expected);
                    return;
                default:
                    if (Value(target, env, null) is not null) NotCallable(call, target);
                    return;
            }
        }

        private void SubjectCallee(ItExpressionSyntax target, string ownerName, ImmutableDictionary<string, Symbol> env)
        {
            var applied = new Symbol.Declaration(typer._module.Name, ownerName);
            // The engine's typing reads `it(…)` as the call `F(…)` it once rewrote it to, where a member,
            // binder or parameter named `F` shadows the function, to keep the verdicts of those claims on
            // purpose: the call then names what the shadowing name names, and takes no slots, type or handling
            // of the function's.
            if (typer._analysis.ReadsShadowedSubjectsByName && env.TryGetValue(ownerName, out var shadowing))
            {
                _typed.RecordSymbol(target, shadowing);
                _typed.RecordSubjectReadByName(target, applied);
                return;
            }
            _typed.RecordSymbol(target, applied);
        }

        private void NamedCallee(
            CallExpressionSyntax call, SyntaxView target, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var outer = _current;
            _current = sites.Find(target) ?? _current;
            if (typer.ResolveCallee(target, env, _current, expected) is { } symbol)
            {
                if (target is NameExpressionSyntax && IsValue(symbol)) NotCallable(call, target);
                _typed.RecordSymbol(target, symbol);
                // The receiver of a dotted call stays the option it is written as; its read takes the value.
                if (target is QualifiedNameExpressionSyntax guarded && typer._guardedPrefixes.TryGetValue(guarded, out var written))
                    _typed.RecordPathPrefix(guarded.Location, guarded.Parts.Count - 1, written);
                if (target is QualifiedNameExpressionSyntax path && symbol is Symbol.Member)
                {
                    PathPrefixes(path, env);
                    if (path.Parts.Count > 0 && env.TryGetValue(path.Parts[0], out var head))
                        _typed.RecordPathHead(path, head);
                }
            }
            else
                NoCallee(call, target, typer._rejectionTargets.Contains(target) || NamesALeftOutType(target)
                    ? null
                    : $"`{SyntaxSpelling.Spell(target)}` names nothing callable here");
            _current = outer;
        }

        private void MemberCallee(
            CallExpressionSyntax call, MemberAccessExpressionSyntax member, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (member is not { Object: { } memberObj, MemberName: { } memberName }) return;
            if (!_analysis.TakesAReceiver(memberName)) typer._wantsPayload.Add(memberObj);
            var receiverExpected = expected is not null
                && (IsBuiltIn(expected, "Map")
                    || IsBuiltIn(expected, "List") && memberName == "add"
                       && ListBuilders.Leaves(memberObj).Any())
                && IntrinsicCallSignatures.CollectionOperation(memberName) is
                    { ResultKind: CollectionResultKind.Receiver }
                    ? _analysis.ResolveBaseType(expected)?.Base
                    : EmptyListAtItsContract(member);
            if (receiverExpected is null && !IntrinsicMemberCalls.IsReserved(memberName)
                && typer.FunctionSymbol(memberName) is { } declared
                && typer.FunctionNamed(declared.Module, declared.Name) is { FunctionKind: not FunctionKind.Extern } function
                && function.Params.Count == call.Arguments.Count + 1
                && function.Params[0].Type is { } firstParamType
                && _analysis.BindTypeIn(firstParamType, declared.Module) is { } declaredReceiver)
            {
                typer.Source(memberObj, $"parameter '{function.Params[0].Name}' of "
                    + CalleeSpelled(memberName, "function"));
                Value(memberObj, env, declaredReceiver, receiver: true);
                return;
            }
            if (receiverExpected is not null
                || _analysis.ReceiverCallParameterSlots(member) is not [{ } receiverParameter, ..]
                || _analysis.BindType(receiverParameter.Type) is not { } receiverSlot)
            {
                ReceiverValue(member, env, receiverExpected);
                return;
            }
            var start = _holes.Count;
            var merges = new HashSet<SyntaxView>(typer._contextFreeMerges);
            var inherited = new HashSet<SyntaxView>(_inherited);
            var followers = new HashSet<SyntaxNode>(_followers, SyntaxByReference.Instance);
            Value(memberObj, env, null);
            if (_typed.TypeOf(memberObj) is not { } own
                    ? _typed.HasSiblingRefusalBelow(memberObj, _analysis)
                    : UnfinishedWithin(own) || ConversionLattice.Between(own, receiverSlot, _analysis) is not null)
            {
                Retract(start, _holes.Count);
                typer._contextFreeMerges.RemoveWhere(node => !merges.Contains(node));
                _inherited.RemoveWhere(node => !inherited.Contains(node));
                _followers.RemoveWhere(node => !followers.Contains(node));
                foreach (var node in WithinReceiver(memberObj)) _typed.ForgetJoin(node);
                typer.Source(memberObj, $"parameter '{receiverParameter.Name}' of "
                    + CalleeSpelled(memberName, "function"));
                Value(memberObj, env, receiverSlot);
            }
        }

        private static bool IsValue(Symbol symbol) =>
            symbol is Symbol.Parameter or Symbol.Let or Symbol.LambdaParam or Symbol.ArmBinder or Symbol.ForallBinder or Symbol.Field;

        private void NotCallable(CallExpressionSyntax call, SyntaxView target) =>
            NoCallee(call, target, $"`{SyntaxSpelling.Spell(target)}` is a value, and only a function can be called");

        // No parameter gives a lambda argument its type, so the untyped lambda follows from the callee.
        private void NoCallee(CallExpressionSyntax call, SyntaxView target, string? message)
        {
            Hole(target, message);
            foreach (var lambda in call.Arguments.OfType<LambdaExpressionSyntax>()) _followers.Add(lambda.Node);
        }

        // A completed-call context is not a destination for a written receiver's stored conversion.
        private void ReceiverValue(MemberAccessExpressionSyntax member, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (member.Object is not { } memberObj)
                return;
            var outer = _writtenMapReceivers;
            HashSet<SyntaxView>? projected = null;
            if (expected is not null && IsBuiltIn(expected, "Map")
                && member.MemberName is { } memberName
                && IntrinsicMemberCalls.IsReserved(memberName)
                && IntrinsicCallSignatures.CollectionOperation(memberName) is { ResultKind: CollectionResultKind.Receiver } contract)
                _writtenMapReceivers = projected = new HashSet<SyntaxView>(ResultFlow.Leaves(memberObj).Where(leaf =>
                    (leaf is ConstructExpressionSyntax { Type: { Name: "Map", TypeArgs.Count: > 0 } writtenType }
                        ? _analysis.ConstructType(writtenType) : Peek(leaf)) is { } source && IsBuiltIn(source, "Map")
                    && ConversionLattice.Between(source, expected, _analysis) is null
                    && ConversionLattice.StoredLands(source, expected, _analysis)
                    && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, source, _analysis) is not null));
            try
            {
                // When every arm supplies its own map, the receiver joins before the call converts its result.
                var independent = projected is { Count: > 0 } && ResultFlow.Leaves(memberObj).All(projected.Contains);
                Value(memberObj, env, independent ? null : expected);
                // A mixed branch can join at a different entry type; that receiver join is a real destination.
                if (projected is { Count: > 0 }
                    && _typed.TypeOf(memberObj) is { } joined)
                    foreach (var leaf in projected)
                        if (_typed.TypeOf(leaf) is { } source && !ModuleAnalysis.SameType(source, joined)
                            && ConversionLattice.StoredLands(source, joined, _analysis))
                        {
                            _expectedAt[leaf] = joined;
                            if (ConversionLattice.Between(source, joined, _analysis) is { } conversion)
                                _typed.RecordConversion(leaf, conversion, joined);
                            else
                                _typed.RecordMisfit(leaf, joined);
                        }
            }
            finally { _writtenMapReceivers = outer; }
        }

        private void GenericRow(
            CallExpressionSyntax call, TransitionHead head, BoundType generic, ImmutableDictionary<string, Symbol> env)
        {
            var parameters = generic.TypeArguments
                .Select(a => (BoundTypeIdentity.TypeParameter)a.Identity)
                .ToList();
            var (module, declaration) = (parameters[0].ModuleName, parameters[0].DeclarationName);
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            BoundType? Instance() => parameters.All(p => bindings.ContainsKey(p.Name))
                ? generic with { TypeArguments = [.. parameters.Select(p => bindings[p.Name][0])] }
                : null;

            SyntaxView? receiver = null;
            var refused = false;
            if (head.Previous is { } prior && _typed.TypeOf(prior) is { } carried && SameDeclaration(carried, generic)
                && !MentionsTypeParameter(carried))
                BindEvidence(generic, carried, module, declaration, bindings, call);
            foreach (var argument in call.Arguments)
            {
                var slot = head.Slots.TryGetValue(argument, out var declared) ? declared : null;
                if (slot is not null && ReferenceEquals(slot, generic))
                {
                    receiver = argument;
                    continue;
                }
                if (slot is null || !MentionsTypeParameter(slot))
                {
                    Value(argument, env, slot);
                    continue;
                }
                var known = Instance();
                if (Value(argument, env, known is null ? null : _analysis.Instantiated(slot, known)) is { } actual
                    && (known is null || !LandsPartByPart(argument) && !(argument is ConstructExpressionSyntax map && OpenMap(map)))
                    && !BindEvidence(slot, actual, module, declaration, bindings, argument))
                    refused = true;
            }
            if (receiver is not null)
            {
                if (Instance() is { } known)
                    Value(receiver, env, known);
                else
                {
                    typer._unpinnedRowValues.Add(receiver);
                    if (Value(receiver, env, null) is { } actual && SameDeclaration(actual, generic)
                        && !BindEvidence(generic, actual, module, declaration, bindings, receiver))
                        refused = true;
                }
            }

            if (Instance() is { } instance)
            {
                _genericRowInstances[call] = instance;
                if (head.Expected?.EqualityValue is { } value)
                    typer._rootSlots[value] = instance;
                foreach (var item in head.Expected?.PatternItems ?? [])
                    if (item.Value is not null)
                        typer._typed.RecordFieldOwner(item.Node, instance);
                return;
            }
            // A sibling refusal is that pair's one diagnostic.
            if (refused) return;
            var record = _analysis.DeclarationOf(generic)?.Declaration is RecordDeclarationSyntax;
            // A claim over each state of a record reads its fields, whatever the parameters are.
            if (record && receiver is NameExpressionSyntax) return;
            if (head.Expected?.EqualityValue is { } unpinned)
                typer._unpinnedRowValues.Add(unpinned);
            var missing = parameters.Where(p => !bindings.ContainsKey(p.Name)).Select(p => $"`{p.Name}`").ToList();
            var written = string.Join(" and ", missing);
            Hole(call,
                $"A verify row of {(record ? "shape" : "union")} "
                    + $"'{declaration}<{string.Join(", ", parameters.Select(p => p.Name))}>' cannot name "
                    + $"the instantiation it runs: nothing in `{SyntaxSpelling.Spell(call)}` pins {written}; "
                    + $"pass a value of {written} to a parameter typed by it"
                    + (receiver is null ? "" : ", or start from a state whose payload holds one"),
                DiagnosticCodes.GenericTypeArgumentsNotSpelled);
        }

        private List<BoundType?>? CallSlots(CallExpressionSyntax call, BoundType? expected)
        {
            if (typer._transitionHeads.TryGetValue(call, out var transition))
                return call.Arguments.Select(a => transition.Slots.TryGetValue(a, out var slot) ? slot : null).ToList();
            if (call.Target is not { } callTarget)
                return null;
            if (callTarget is ItExpressionSyntax && rowOwner is not null && _typed.SubjectReadByName(callTarget) is null)
            {
                var subjectSlots = call.Arguments.Select((arg, i) => SubjectSlot(rowOwner, i,
                    arg is FieldAssignmentSyntax { Path: [var label] } ? label : null)).ToList();
                Sources(call, i => subjectSlots[i] is var (_, name, kind)
                    ? Analysis.Binding.RowSlot.SourceIn(kind, name, $"function '{rowOwner.Name}'")
                    : null);
                return subjectSlots.Select(slot => slot?.Type is { } type ? _analysis.BindType(type) : null).ToList();
            }
            if (call.Arguments.Any(a => a is FieldAssignmentSyntax))
            {
                var symbol = _typed.SymbolOf(callTarget) as Symbol.Declaration;
                var function = symbol is null ? null : typer.FunctionNamed(symbol.Module, symbol.Name);
                var inputs = CallInputs(call, function, _typed);
                if (inputs.IsEmpty) return null;
                var callParameters = function!.Params;
                for (var i = 0; i < inputs.Length; i++)
                    typer.Source(call.ArgumentValue(i), $"parameter '{callParameters[inputs[i].Slot].Name}' of {CalleeSpelled(callTarget, "function")}");
                return inputs.Select(input => callParameters[input.Slot].Type is { } t
                    ? _analysis.BindTypeIn(t, symbol!.Module) : null).ToList();
            }
            if (callTarget is QualifiedNameExpressionSyntax { Parts: ["List", "Repeat"] } && call.Arguments.Count == 2)
                return [Argument(expected, "List", 0, 1), _analysis.BuiltInType("Integer", call.Location)];
            if (callTarget is QualifiedNameExpressionSyntax { Parts: [var ownerName, var methodName] }
                && _current?.Binders.Contains(ownerName) != true
                && IntrinsicCallSignatures.ConstructorArguments(ownerName, methodName) is { } arguments)
            {
                Sources(call, i => $"argument {i + 1} of `{ownerName}.{methodName}`");
                return arguments.Select(arg => IntrinsicCallSignatures.ArgumentSlot(
                    arg, null, null, null, _analysis, call.Location)).ToList();
            }
            // `Zone.Of` reads literal text; every other built-in constructor counts in whole numbers.
            if (callTarget is QualifiedNameExpressionSyntax { Parts: [var built, var constructor] }
                && (built, constructor) is not ("Zone", "Of")
                && BuiltInConstructors.Named(built, constructor) is { IsValue: false }
                && _current?.Binders.Contains(built) != true)
            {
                Sources(call, i => $"argument {i + 1} of `{built}.{constructor}`");
                return [.. call.Arguments.Select(_ => _analysis.BuiltInType("Integer", call.Location))];
            }
            if (Argument(ListBuiltAt(call, expected), "List", 0, 1) is { } addedElement)
                return [addedElement];
            if (IntrinsicMember(callTarget) is var (member, receiver) && IntrinsicSlots(member, receiver, call) is { } intrinsic)
                return intrinsic;
            if (_typed.SymbolOf(callTarget) is Symbol.Variant { Owner: var caseOwner, Name: var caseName }
                && _analysis.VariantDomainOf(caseOwner, typer.InjectionScope)?.TypeCaseOf(caseName) is not null)
            {
                Sources(call, i => $"payload {i + 1} of {CalleeSpelled(callTarget, "variant")}");
                return [.. call.Arguments.Select(_ => _analysis.CaseTypeOf(caseOwner, caseName, typer.InjectionScope) is { } caseType
                    && !MentionsTypeParameter(caseType) ? caseType : null)];
            }
            // A variant's payload fields are the slots of its construction.
            if (_typed.SymbolOf(callTarget) is Symbol.Variant { Owner: var owner, Name: var variant }
                && (owner.TypeArguments.Count == 0 || _analysis.GenericUnionOf(owner) is not null)
                && _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant) is { } payload)
            {
                var slots = payload.Select(field => _analysis.BindType(field.Type) is { } bound
                        && _analysis.Instantiated(bound, owner) is var instantiated
                        && !MentionsTypeParameter(instantiated)
                    ? instantiated
                    : null).ToList();
                if (owner.TypeArguments.Count > 0)
                    for (var i = 0; i < call.Arguments.Count && i < slots.Count; i++)
                        if (slots[i] is not null)
                            _payloadSlots[call.Arguments[i]] = $"payload field '{payload[i].Name}' of variant '{owner.Name.Head}.{variant}'";
                Sources(call, i => $"payload {i + 1} of {CalleeSpelled(callTarget, "variant")}");
                return slots;
            }
            if (_typed.SymbolOf(callTarget) is Symbol.Declaration declaration
                && typer.FunctionNamed(declaration.Module, declaration.Name) is { } callee)
            {
                Sources(call, i => i < callee.Params.Count ? $"parameter '{callee.Params[i].Name}' of {CalleeSpelled(callTarget, "function")}" : null);
                return callee.Params.Select(p => p.Type is { } pType ? _analysis.BindTypeIn(pType, declaration.Module) : null).ToList();
            }
            var parameters = callTarget switch
            {
                MemberAccessExpressionSyntax access => _analysis.ReceiverCallParameterSlots(access) is { Count: > 0 } withReceiver
                    ? withReceiver.Skip(1).ToList()
                    : null,
                _ => _analysis.CallParameterSlots(callTarget, _current?.Binders),
            };
            if (parameters is not null)
                Sources(call, i => i < parameters.Count && parameters[i] is { } p ? $"parameter '{p.Name}' of {CalleeSpelled(callTarget, "function")}" : null);
            return callTarget is MemberAccessExpressionSyntax
                ? parameters?.Select(p => p is null ? null : _analysis.BindType(p.Type)).ToList()
                : _analysis.CallParameterTypes(callTarget, _current?.Binders)?.Select(type => type?.Bind(_analysis)).ToList();
        }

        private void Sources(CallExpressionSyntax call, Func<int, string?> source)
        {
            for (var i = 0; i < call.Arguments.Count; i++)
                typer.Source(call.Arguments[i], source(i));
        }

        private void Assignment(SyntaxView assignment, ImmutableDictionary<string, Symbol> env, BoundType? owner)
        {
            switch (assignment)
            {
                case FieldAssignmentSyntax field:
                {
                    if (field.Key is { } key) Value(key, env, null);
                    if (field.Value is not { } val) return;
                    if (field.Path.Count > 0 && owner is not null)
                        typer.Source(val, FieldSource(owner, field.Path));
                    Value(val, env, field.Path.Count == 0 ? null : typer.PathSlot(owner, field.Path));
                    return;
                }
                case IndexedFieldAssignmentSyntax indexed:
                {
                    var slot = owner;
                    foreach (var segment in indexed.Segments)
                    {
                        slot = slot is null || segment.FieldName is not { } segName ? null : _analysis.MemberTypeOf(slot, segName);
                        if (segment.Index is not { } segIndex) continue;
                        // A map's key is a slot of the map's key type, and a list's index is a whole number.
                        Value(segIndex, env, Argument(slot, "Map", 0, 2)
                            ?? (Argument(slot, "List", 0, 1) is null ? null : _analysis.BuiltInType("Integer", segIndex.Location)));
                        slot = Argument(slot, "List", 0, 1) ?? Argument(slot, "Map", 1, 2);
                    }
                    if (indexed.Value is not { } indexedVal) return;
                    if (owner is not null)
                        typer.Source(indexedVal, $"field '{string.Join(".", indexed.Segments.Select(s => s.Index is null ? s.FieldName : s.FieldName + "[…]"))}' of '{owner.Name.Head}'");
                    Value(indexedVal, env, slot);
                    return;
                }
                default:
                    Value(assignment, env, null);
                    return;
            }
        }

        private void ExpectationAssignment(FieldExpectationSyntax expectation, ImmutableDictionary<string, Symbol> env, BoundType? owner)
        {
            if (expectation.Value is not { } val)
                return;
            if (expectation.Path is { Count: > 0 } path)
            {
                if (owner is not null)
                    typer.Source(val, FieldSource(owner, path));
                Value(val, env, typer.PathSlot(owner, path));
            }
            else
                Value(val, env, null);
        }

        private void Construct(ConstructExpressionSyntax construct, ImmutableDictionary<string, Symbol> env, BoundType? type,
            Func<FieldAssignmentSyntax, bool>? only = null)
        {
            var ctorType = construct.Type;
            var record = type ?? (ctorType is null ? null : _analysis.ConstructType(ctorType));
            if (only is null && ctorType is not null) _typed.RecordType(ctorType, record);
            var builds = _analysis.IsRecord(record);
            var constructSlots = ctorType is null ? null : _analysis.ConstructFieldSlots(ctorType);
            var ctorName = ctorType?.Name;
            var fields = constructSlots?.Select(slot => slot.Field).ToList()
                ?? (ctorName is not null && ctorName.IndexOf('.') < 0 && ctorType!.TypeArgs.Count == 0
                    && typer.VariantOf(ctorName, type) is Symbol.Variant { Owner: var owner, Name: var variant }
                    && owner.TypeArguments.Count == 0
                        ? _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant)
                        : null)
                ?? (ctorName is not null && ctorName.IndexOf('.') >= 0 && type is { TypeArguments.Count: 0 } built
                    && _analysis.DeclarationOf(built)?.Declaration is UnionDeclarationSyntax or ErrorDeclarationSyntax
                        ? _analysis.VariantDomainOf(built, typer.InjectionScope)?.PayloadOf(ctorName.Split('.')[^1])
                        : null);
            BoundType? key = null, entry = null;
            if (Argument(type, "Map", 0, 2) is { } mapKey)
            {
                key = mapKey;
                entry = Argument(type, "Map", 1, 2);
            }
            foreach (var assignment in construct.Assignments.Where(only ?? (_ => true)))
            {
                if (assignment.Key is { } mapEntryKey)
                {
                    Value(mapEntryKey, env, key);
                    if (assignment.Value is { } mapEntryVal) Value(mapEntryVal, env, entry);
                    continue;
                }
                if (assignment.Value is not { } val) continue;
                var name = assignment.Path.Count > 0 ? assignment.Path[0] : null;
                var slot = name is null || type is null ? null : _analysis.MemberTypeOf(type, name);
                if (slot is null && name is not null)
                    slot = constructSlots is not null
                        ? constructSlots.FirstOrDefault(f => f.Field.Name == name).Type?.Bind(_analysis)
                        : fields?.FirstOrDefault(f => f.Name == name) is { } declared ? _analysis.BindType(declared.Type) : null;
                if (assignment.Path.Count > 1 && (builds ? record : PayloadCase(construct, type)) is { } holder)
                {
                    typer._pathValues.Add(val);
                    slot = typer.PathSlot(holder, assignment.Path);
                    typer.Source(val, FieldSource(holder, assignment.Path));
                }
                else if (name is not null && type is not null)
                    typer.Source(val, $"field '{name}' of '{type.Name.Head}'");
                ValueAt(assignment.Path.Count == 1 && WritesASlot(fields?.FirstOrDefault(field => field.Name == name)), val, env, slot);
            }
        }

        private BoundType? PayloadCase(ConstructExpressionSyntax construct, BoundType? owner) =>
            owner is not null && construct.Type?.Name is { } name
            && _analysis.CaseTypeOf(owner, name.Split('.')[^1], typer.InjectionScope)
                is { Identity: BoundTypeIdentity.Case } @case
                ? @case
                : null;

        private (string Name, BoundType? Receiver)? IntrinsicMember(SyntaxView target) => target switch
        {
            MemberAccessExpressionSyntax { Object: { } obj, MemberName: { } memberName } => (memberName, _typed.TypeOf(obj)),
            QualifiedNameExpressionSyntax { Parts.Count: > 1 } path when _typed.SymbolOf(path) is Symbol.Member { Owner: { } owner } =>
                (path.Parts[^1], owner),
            // The receiver of a member read off a case or a built-in value, such as `Color.Red.Text.contains("R")`.
            QualifiedNameExpressionSyntax { Parts.Count: > 2 } path when _typed.SymbolOf(path) is Symbol.BuiltIn
                || _typed.SymbolOf(path) is Symbol.Member && _typed.PathPrefixCaseOf(path.Location) is not null =>
                (path.Parts[^1], typer.Reader.SynthesizePath(
                    [.. path.Parts.Take(path.Parts.Count - 1)], path.Location, EmptyScope, EmptyTypes, null, _analysis)),
            QualifiedNameExpressionSyntax { Parts.Count: > 1 } path when _typed.SymbolOf(path) is Symbol.Member =>
                (path.Parts[^1], null),
            _ => null,
        };

        /// <summary>The operation that calls one of its <paramref name="arguments"/> arguments, when the receiver has it.</summary>
        private CollectionOperationContract? CallbackContract((string Name, BoundType? Receiver)? member, int arguments) =>
            member is (var name, { } receiver)
            && IntrinsicCallSignatures.CollectionOperation(name) is { CallbackArity: > 0 } contract
            && IntrinsicCallSignatures.Accepts(contract, arguments)
            && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _analysis) is not null
                ? contract
                : null;

        /// <summary>Whether <paramref name="call"/> resolves to something that takes values; another rule reports a
        /// target that names nothing.</summary>
        private bool TakesValues(CallExpressionSyntax call, SyntaxView target, (string Name, BoundType? Receiver)? member) =>
            member is { } called ? called.Receiver is not null && IntrinsicMemberCalls.IsReserved(called.Name)
            : target is not (NameExpressionSyntax or QualifiedNameExpressionSyntax)
                || CalledFunction(call) is not null
                || _analysis.AliasCall(target, _current?.Binders) is not null
                || _typed.SymbolOf(target) is Symbol.Variant;

        private void RefuseCallback(LambdaExpressionSyntax lambda, SyntaxView target) =>
            _refusedCallbacks[lambda] = "a lambda is the callback of a collection operation, such as "
                + $"`xs.map(x => ...)`, and {CalleeName(target)} takes a value here";

        private static string CalleeName(SyntaxView target) => target switch
        {
            NameExpressionSyntax { Name: { } name } => $"`{name}`",
            QualifiedNameExpressionSyntax { Parts: { Count: > 0 } parts } => $"`{string.Join(".", parts)}`",
            MemberAccessExpressionSyntax { MemberName: { } member } => $"`{member}`",
            _ => "this call",
        };

        /// <summary>The name of the function that <paramref name="value"/> names without a call.</summary>
        private string? NamedFunction(SyntaxView value, ImmutableDictionary<string, Symbol> env)
        {
            IReadOnlyList<string>? parts = value switch
            {
                NameExpressionSyntax { Name: { } name } => [name],
                QualifiedNameExpressionSyntax { Parts: { Count: > 0 } path } => path,
                _ => null,
            };
            return parts is not null && !ValueHead(parts, env, _current) && _analysis.NamesAFunction(parts)
                ? string.Join(".", parts)
                : null;
        }

        private static string CallbackRefusal(CollectionOperationContract contract, string given, string? write) =>
            $"`{contract.Name}` takes a callback, and {given}; write `{write ?? $"{contract.CallbackHead} => ..."}`";

        private List<BoundType?>? IntrinsicSlots(string member, BoundType? receiver, CallExpressionSyntax call)
        {
            // A byte string's members count bytes (§10.1).
            if (receiver is not null
                && _analysis.ResolveBaseType(receiver)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Bytes" } }
                && BytesMembers.Of(member) is { Parameter: { } counted, Arity: var arity } && arity == call.Arguments.Count)
                return [_analysis.BuiltInType(counted, call.Location)];
            if (receiver is null
                || _analysis.ResolveBaseType(receiver)?.Base is not
                    { Identity: BoundTypeIdentity.BuiltIn kind } baseType
                || IntrinsicCallSignatures.ArgumentsOf(kind.Name, member) is not { Count: > 0 } slots)
                return null;
            // Of the types that a scalar's member takes, only a `Duration` types a literal. The analyzer judges the others.
            if (kind.Name is not ("List" or "Map" or "Set") && slots.All(slot => slot.Type != "Duration")) return null;
            return slots
                .Select(slot => IntrinsicCallSignatures.ArgumentSlot(slot, baseType, _analysis, call.Location))
                .ToList();
        }

        private BoundType? ReducedElement(BoundType? receiver, LambdaExpressionSyntax combine)
        {
            if (receiver is not null
                && IntrinsicCallSignatures.CollectionOperation("reduce") is { } contract
                && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _analysis)?.Element is { } element)
                return element;
            return LambdaSiteType(combine, 1);
        }

        private BoundType? LambdaSiteType(LambdaExpressionSyntax lambda, int index)
        {
            var parameters = lambda.Parameters;
            if (lambda.Body is not { } body || index >= parameters.Count || sites.Find(body) is not { } site) return null;
            var paramName = parameters[index];
            if (site.BoundTypes.TryGetValue(paramName, out var bound)) return bound;
            return site.Types.TryGetValue(paramName, out var declared) ? _analysis.BindType(declared) : null;
        }

        /// <summary>The recorded type of each parameter of <paramref name="lambda"/>, or null when one is untyped.</summary>
        private List<BoundType>? LambdaParameterTypes(LambdaExpressionSyntax lambda)
        {
            var types = new List<BoundType>(lambda.Parameters.Count);
            for (var i = 0; i < lambda.Parameters.Count; i++)
            {
                if (!_typed.TryGetLambdaParameter(lambda, i, out var type) || type is null) return null;
                types.Add(type);
            }
            return types;
        }

        /// <summary>The type of a lambda's value: its expression body's, or the join of the values a block body
        /// returns. Returns that share no join still give the result slot they each convert to.</summary>
        private BoundType? LambdaBodyType(LambdaExpressionSyntax lambda, SyntaxView body)
        {
            if (!SyntaxBlockReturn.IsLambdaBody(body)) return _typed.TypeOf(body);
            var results = new List<BoundType>();
            foreach (var result in SyntaxBlockReturn.LambdaResults(body))
            {
                if (_typed.TypeOf(result) is not { } type) return null;
                results.Add(type);
            }
            return results.Count == 0 ? null
                : BlockJoin(results, body) ?? (_lambdaResults.TryGetValue(lambda, out var slot) ? slot : null);
        }

        /// <summary>The join of a block's returns, drawn as the join of a `? :` conditional's branches is.</summary>
        private BoundType? BlockJoin(List<BoundType> types, SyntaxView block) =>
            TypesJoin(types, block)
            ?? (Join(block, _typed.TypeOf, _analysis) is { Agrees: true, Unknown: false, Type: { } landing } ? landing : null);

        private void Lambda(LambdaExpressionSyntax lambda, ImmutableDictionary<string, Symbol> env)
        {
            var names = lambda.Parameters;
            var parameters = new BoundType?[names.Count];
            for (var i = 0; i < names.Count; i++)
                parameters[i] = _lambdaHints.TryGetValue((lambda, i), out var hint) && hint is not null ? hint : LambdaSiteType(lambda, i);
            // A callback over a value that has no type keeps a parameter that is not open.
            if (_untyped.Contains(lambda.Node) && parameters.All(parameter => parameter is not null && !UnfinishedWithin(parameter)))
                _untyped.Remove(lambda.Node);
            else if (_untyped.Contains(lambda.Node))
            {
                Array.Clear(parameters, 0, parameters.Length);
                _followers.Add(lambda.Node);
                _typed.RecordRefusedPatternBinder(lambda);
            }
            _typed.RecordLambdaParameters(lambda, [.. parameters]);
            var untypedAt = Array.IndexOf(parameters, null);
            // A refused lambda still has its body typed, so the names it reads stay read. The holes that body leaves
            // follow from the refusal, and do not hide it; a refused lambda inside it is still reported.
            if (_refusedCallbacks.TryGetValue(lambda, out var refusal))
            {
                var bodyHoles = _holes.Count;
                LambdaBody(lambda, env);
                for (var i = bodyHoles; i < _holes.Count; i++)
                    if (!IsRefusedCallback(_holes[i].Node))
                        _holes[i] = _holes[i] with { Message = null };
                Hole(lambda, refusal, DiagnosticCodes.IntrinsicCallTypeMismatch);
                return;
            }
            if (untypedAt >= 0)
                Hole(lambda, _followers.Contains(lambda.Node) ? null : $"the type of the lambda parameter `{names[untypedAt]}` cannot be inferred here");
            LambdaBody(lambda, env);
        }

        private void LambdaBody(LambdaExpressionSyntax lambda, ImmutableDictionary<string, Symbol> env)
        {
            var names = lambda.Parameters;
            if (lambda.Body is not { } body)
                return;
            var bodyEnv = env;
            for (var i = 0; i < names.Count; i++)
                bodyEnv = bodyEnv.SetItem(names[i], new Symbol.LambdaParam(names[i], lambda, i));
            var result = _lambdaResults.TryGetValue(lambda, out var slot) ? slot : null;
            if (lambda.BlockBody is not { } block)
            {
                Value(body, bodyEnv, result);
                return;
            }
            // A `return` in the block gives the lambda's value, so it takes the lambda's result slot. Without a slot,
            // the returns meet at their join, as the branches of a `? :` do: a `None` or `[]` waits for it, and a
            // value of another type converts to it.
            var (outerReturn, outerOpen) = (returnSlot, _openLambdaReturns);
            returnSlot = result;
            _openLambdaReturns = result is null ? [] : null;
            try
            {
                Statement(block, ref bodyEnv, result);
                if (_openLambdaReturns is { Count: > 0 } open)
                {
                    _openLambdaReturns = null;
                    var known = open.Where(returned => !HoleShaped(returned.Value)).ToList();
                    var join = known.Count > 0 && known.All(returned => returned.Type is not null)
                        ? BlockJoin([.. known.Select(returned => returned.Type!)], block)
                        : null;
                    foreach (var (value, at, type) in open)
                        if (type is null ? HoleShaped(value) : join is not null && !ModuleAnalysis.SameType(type, join))
                            Value(value, at, join);
                }
                // The reader joins a block's returns without a numeric join or the result slot, so it takes the
                // lambda's value from here.
                if (LambdaBodyType(lambda, block) is { } produced) _typed.RecordType(block, produced);
            }
            finally
            {
                (returnSlot, _openLambdaReturns) = (outerReturn, outerOpen);
            }
        }

        /// <summary>The values the returns of the innermost slot-less lambda block hold, with their scope and their
        /// own type; null for a hole-shaped value, which waits for the join.</summary>
        private List<(SyntaxView Value, ImmutableDictionary<string, Symbol> Env, BoundType? Type)>? _openLambdaReturns;

        private void Match(MatchExpressionSyntax match, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            BoundType? subject = null;
            if (match.Subject is { } matchSubject)
            {
                typer._keepsOption.Add(matchSubject);
                subject = Value(matchSubject, env, null);
            }
            MatchArms(match, subject, env, expected);
        }

        public Dictionary<SyntaxView, string>? FoldErrors { get; private set; }

        // Its own method, so a level of a nested subject does not hold the stack of the arms (ADR-0104).
        private void MatchArms(
            MatchExpressionSyntax match, BoundType? subject, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            // A match inside a dead arm is dead as a whole; restore that state on the way out.
            var outerDead = _deadArm;
            var fold = match.IsFold ? StructuralFold.Bind(match, subject, _analysis,
                (node, message) => (FoldErrors ??= [])[node] = message) : null;
            if (fold is not null) _typed.RecordFold(match, fold);

            void ProjectChildren(HashSet<SyntaxNode> binders)
            {
                if (fold is null) return;
                foreach (var binder in binders)
                    if (_typed.PatternSlotOf(binder) is { } field)
                        _typed.RecordType(binder, StructuralFold.Project(field, fold.Input, fold.Result, _analysis));
            }

            var form = HandlingOf(match);
            var errors = form is not null ? _analysis.BindTypeIn(form.Errors, form.ErrorsModule) : null;
            if (form is not null)
            {
                _typed.RecordHandling(match, form);
                if (match.Subject is { } subj && subject is not null && errors is not null)
                    _typed.RecordType(subj, _analysis.BuiltInType("Result", [subject, errors], subj.Location));
            }
            var holeSlot = expected;
            var untyped = new List<(SyntaxView, ImmutableDictionary<string, Symbol>, int, int)>();
            var typedBodies = new List<(SyntaxView, ImmutableDictionary<string, Symbol>, int, int)>();
            var contexts = new List<(MatchArmSyntax Arm, HashSet<SyntaxNode> Binders,
                ImmutableDictionary<string, Symbol> Env, BoundSite? Site, BoundType? Subject, int Start, int End)>();
            foreach (var arm in match.Arms.OrderBy(arm => HoleShaped(arm.Body)))
            {
                var armBinders = HirReader.ArmBindingIdentifiers(arm.Pattern).ToList();
                var binders = new HashSet<SyntaxNode>(armBinders.Select(b => b.Syntax), SyntaxByReference.Instance);
                var armEnv = env;
                foreach (var binder in armBinders)
                {
                    armEnv = armEnv.SetItem(binder.Name, new Symbol.ArmBinder(binder.Name, binder.Syntax));
                    if (match.Subject is not null)
                        _binderSubjects[binder.Syntax] = match.Subject;
                }
                var bodySite = (arm.Body is null ? null : sites.Find(arm.Body)) ?? (arm.Guard is null ? null : sites.Find(arm.Guard));
                _patternEnv = env;
                var armSubject = form is not null && errors is not null && arm.Pattern is not null
                    && arm.Pattern is not (WildcardPatternSyntax or NameExpressionSyntax { Name: "_" } or NamePatternSyntax { Name: "_" })
                    && !RejectionSites.IsValueArm(form, arm.Pattern, _analysis)
                        ? errors
                        : subject;
                var start = _holes.Count;
                typer._handledErrors = form is not null && ReferenceEquals(armSubject, errors) ? errors : null;
                if (arm.Pattern is not null)
                    Pattern(arm.Pattern, armSubject, binders, bodySite);
                ProjectChildren(binders);
                typer._handledErrors = null;
                contexts.Add((arm, binders, armEnv, bodySite, armSubject, start, _holes.Count));
            }
            var live = new HashSet<MatchArmSyntax>(
                MatchArmSubsumption.LiveArmsDuringTyping(
                    match, MatchArmSubsumption.Decide(form, subject, _analysis), _typed)
                    .Select(entry => entry.Arm));
            for (var i = contexts.Count - 1; i >= 0; i--)
            {
                var context = contexts[i];
                if (live.Contains(context.Arm)) continue;
                Retract(context.Start, context.End);
                _deadArm = true;
                _patternEnv = env;
                typer._handledErrors = form is not null && ReferenceEquals(context.Subject, errors) ? errors : null;
                if (context.Arm.Pattern is not null)
                    Pattern(context.Arm.Pattern, context.Subject, context.Binders, context.Site);
                ProjectChildren(context.Binders);
                typer._handledErrors = null;
            }
            _deadArm = outerDead;
            foreach (var context in contexts)
            {
                var arm = context.Arm;
                if (expected is null && HoleShaped(arm.Body))
                    holeSlot ??= Results(match.Arms.Select(a => a.Body).OfType<SyntaxView>().Where(body => !HoleShaped(body)), match);
                if (arm.Guard is not null)
                    BooleanCondition(arm.Guard, Value(arm.Guard, context.Env, Boolean(arm.Guard)), "a `when` guard");
                if (arm.Body is not { } armBody) continue;
                var start = _holes.Count;
                if ((expected is null && HoleShaped(armBody)
                        ? EmptyResult(armBody, match, context.Env, holeSlot)
                        : Value(armBody, context.Env, expected)) is null)
                    untyped.Add((armBody, context.Env, start, _holes.Count));
                else
                    typedBodies.Add((armBody, context.Env, start, _holes.Count));
            }
            RetryAtJoin(untyped, match.Arms.Select(arm => arm.Body).OfType<SyntaxView>(), match, expected);
            if (untyped.Count == 0)
                MapsAtJoin(typedBodies, match, expected);
        }

        private RejectionHandling? HandlingOf(MatchExpressionSyntax match)
        {
            if (match.IsFold || match.Subject is not (CallExpressionSyntax or ItExpressionSyntax))
                return null;
            var calleeDecl = match.Subject is CallExpressionSyntax subjectCall
                ? (subjectCall.Target is not null ? _typed.SymbolOf(subjectCall.Target) as Symbol.Declaration : null)
                    ?? (_typed.ReceiverFunctionOf(subjectCall) is { } receiverFn
                        ? new Symbol.Declaration(receiverFn.Module, receiverFn.Name)
                        : null)
                : _typed.SymbolOf(match.Subject) as Symbol.Declaration;
            if (calleeDecl is not null
                && typer.FunctionNamed(calleeDecl.Module, calleeDecl.Name) is { } callee
                && ExternContracts.ReturnsResult(callee)
                && _analysis.DomainsOfModule(calleeDecl.Module) is { } calleeScope)
                return RejectionSites.HandlingFormOf(
                    callee, _analysis.FunctionEmits(calleeDecl.Module, calleeDecl.Name), calleeScope, out _);

            if (match.Subject is not CallExpressionSyntax call)
                return null;
            if (RejectionSites.HandlingFormOfAlias(call, _analysis, out _) is { } aliasForm)
                return aliasForm;

            var site = sites.Find(call) ?? _current;
            var namedScope = new Dictionary<string, string>(StringComparer.Ordinal);
            if (site is { } found)
            {
                // A fact binder has a scope name and no written type.
                foreach (var pair in found.Scope)
                    namedScope[pair.Key] = pair.Value;
                foreach (var pair in found.Types)
                    namedScope[pair.Key] = HirReader.ScopeName(pair.Value, _analysis);
                foreach (var pair in found.BoundTypes)
                    if (!found.Types.ContainsKey(pair.Key))
                        namedScope[pair.Key] = HirReader.ScopeName(pair.Value);
            }
            return TemporalRejectionSites.RejectingMember(call, namedScope, _analysis, _typed) is { } member
                ? RejectionSites.HandlingFormOf(member, call.Location)
                : null;
        }

        private void MapsAtJoin(
            List<(SyntaxView Result, ImmutableDictionary<string, Symbol> Env, int Start, int End)> results,
            SyntaxView branch, BoundType? expected)
        {
            if (expected is not null || !results.Any(result => HoldsOpenMap(result.Result))
                || JoinTypeOf(results.Select(result => result.Result)) is not null
                || ResultJoin(branch) is not { } joined)
                return;
            var again = results
                .Where(result => HoldsOpenMap(result.Result)
                    && _typed.TypeOf(result.Result) is { } own && !ModuleAnalysis.SameType(own, joined))
                .ToList();
            foreach (var (_, _, start, end) in again.OrderByDescending(result => result.Start))
                Retract(start, end);
            foreach (var (result, resultEnv, _, _) in again)
                Value(result, resultEnv, joined);
        }

        private static bool HoldsOpenMap(SyntaxView result) =>
            ResultFlow.Leaves(result).Any(leaf =>
                leaf is ConstructExpressionSyntax construct && OpenMap(construct));

        private void RetryAtJoin(
            List<(SyntaxView Result, ImmutableDictionary<string, Symbol> Env, int Start, int End)> untyped,
            IEnumerable<SyntaxView> results, SyntaxView branch, BoundType? expected)
        {
            if (expected is not null || untyped.Count == 0 || Results(results, branch) is not { } joined)
                return;
            for (var i = untyped.Count - 1; i >= 0; i--)
                Retract(untyped[i].Start, untyped[i].End);
            foreach (var (result, resultEnv, _, _) in untyped)
                Value(result, resultEnv, joined);
        }

        private BoundType? EmptyResult(SyntaxView result, SyntaxView branch, ImmutableDictionary<string, Symbol> env, BoundType? known)
        {
            var judged = JoinTypeOf(ResultFlow.Leaves(branch));
            if (judged is not null && known is not null
                && (OpenWithin(known, _analysis) || Results(BranchResults(branch).Where(peer => !HoleShaped(peer)), branch, judged) is null)
                && Unread(branch))
            {
                // An earlier round may have typed it at that type.
                typer.ForgetRoundsWithin(result);
                known = null;
            }
            if (known is null && LandsAtJoin(judged, result))
            {
                Hole(result, null);
                return null;
            }
            return Value(result, env, known);
        }

        private static bool LandsAtJoin(Func<SyntaxView, BoundType?>? judged, SyntaxView part) =>
            judged is not null && ResultFlow.Leaves(part).All(leaf => judged(leaf) is not null);

        private void Table(TableExpressionSyntax table, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var outerDead = _deadArm;
            var columns = table.InputVars.Select(input => Value(input, env, null)).ToList();
            var holeSlot = expected;
            var untyped = new List<(SyntaxView, ImmutableDictionary<string, Symbol>, int, int)>();
            var typedResults = new List<(SyntaxView, ImmutableDictionary<string, Symbol>, int, int)>();
            var rows = new Dictionary<TableRowSyntax, (HashSet<SyntaxNode> Binders, ImmutableDictionary<string, Symbol> Env, BoundSite? Site, int Start, int End)>();
            foreach (var row in table.Rows)
            {
                var binders = new HashSet<SyntaxNode>(SyntaxByReference.Instance);
                var rowEnv = env;
                foreach (var pattern in row.Patterns)
                    foreach (var binder in HirReader.ArmBindingIdentifiers(pattern))
                    {
                        binders.Add(binder.Syntax);
                        rowEnv = rowEnv.SetItem(binder.Name, new Symbol.ArmBinder(binder.Name, binder.Syntax));
                    }
                var resultSite = row.Result is null ? null : sites.Find(row.Result);
                var patternsStart = _holes.Count;
                CellPatterns(row, binders, resultSite);
                rows[row] = (binders, rowEnv, resultSite, patternsStart, _holes.Count);
            }
            var live = new HashSet<TableRowSyntax>(
                MatchArmSubsumption.LiveRowsDuringTyping(table, columns, _analysis, _typed).Select(entry => entry.Row));
            for (var i = table.Rows.Count - 1; i >= 0; i--)
            {
                var row = table.Rows[i];
                if (live.Contains(row)) continue;
                var context = rows[row];
                Retract(context.Start, context.End);
                _deadArm = true;
                CellPatterns(row, context.Binders, context.Site);
            }
            _deadArm = outerDead;
            foreach (var row in table.Rows.OrderBy(row => HoleShaped(row.Result)))
            {
                if (expected is null && HoleShaped(row.Result))
                    holeSlot ??= Results(table.Rows.Select(r => r.Result).OfType<SyntaxView>().Where(result => !HoleShaped(result)), table);
                if (row.Result is not { } rowResult) continue;
                var rowEnv = rows[row].Env;
                var start = _holes.Count;
                if ((expected is null && HoleShaped(rowResult)
                        ? EmptyResult(rowResult, table, rowEnv, holeSlot)
                        : Value(rowResult, rowEnv, expected)) is null)
                    untyped.Add((rowResult, rowEnv, start, _holes.Count));
                else
                    typedResults.Add((rowResult, rowEnv, start, _holes.Count));
            }
            RetryAtJoin(untyped, table.Rows.Select(row => row.Result).OfType<SyntaxView>(), table, expected);
            if (untyped.Count == 0)
                MapsAtJoin(typedResults, table, expected);

            void CellPatterns(TableRowSyntax row, HashSet<SyntaxNode> binders, BoundSite? resultSite)
            {
                for (var i = 0; i < row.Patterns.Count; i++)
                {
                    _patternEnv = env;
                    Pattern(row.Patterns[i], i < columns.Count ? columns[i] : null, binders, resultSite);
                }
            }
        }


        private ImmutableDictionary<string, Symbol> _patternEnv = ImmutableDictionary<string, Symbol>.Empty;

        public void TransitionPattern(SyntaxView pattern, BoundType? subject)
        {
            var binders = new HashSet<SyntaxNode>(
                HirReader.ArmBindingIdentifiers(pattern).Select(b => b.Syntax), SyntaxByReference.Instance);
            _patternEnv = ImmutableDictionary.Create<string, Symbol>(StringComparer.Ordinal);
            Pattern(pattern, subject, binders, null);
        }

        private bool _deadArm;

        private (Symbol.Variant Case, BoundType? CaseType)? GenericTypeCaseHead(TypeReferenceSyntax written, BoundType? subject)
        {
            if (written.Name is not { } writtenName || written.TypeArgs.Count == 0)
                return null;
            var parts = writtenName.Split('.');
            if (parts.Length > 1
                && (subject is null || _analysis.ResolveBaseType(subject) is not { } resolved
                    || !resolved.AliasPath.Append(resolved.Base).Any(step => NamesUnion(step, [.. parts.Take(parts.Length - 1)]))))
                return null;
            return TypeCaseHead(written, subject, parts.Length == 1 ? null : parts[^1]);

            bool NamesUnion(BoundType step, string[] qualifier) =>
                qualifier.Length == 1 && string.Equals(step.Name.Head, qualifier[0], StringComparison.Ordinal)
                || _analysis.BindPatternQualifier(writtenName, written.Location) is { } named
                   && (ModuleAnalysis.SameType(named, step)
                       || _analysis.ResolveBaseType(named)?.Base is { } namedBase && ModuleAnalysis.SameType(namedBase, step));
        }

        private (Symbol.Variant Case, BoundType? CaseType)? TypeCaseHead(
            TypeReferenceSyntax written, BoundType? subject, string? unqualifiedHead = null)
        {
            var spelled = UnionCases.NameOf(written);
            var union = subject is null ? null : _analysis.ResolveBaseType(subject)?.Base;
            var domain = union is null ? null : _analysis.VariantDomainOf(union, typer.InjectionScope);
            var caseName = domain?.TypeCaseOf(spelled) is not null ? domain.CaseName(spelled) : null;
            var caseType = caseName is null ? null : _analysis.CaseTypeOf(union!, caseName, typer.InjectionScope);
            return caseName is not null
                && (string.Equals(caseName, spelled, StringComparison.Ordinal)
                    || caseType is not null
                       && (unqualifiedHead is null
                           ? _analysis.BindType(written)
                           : _analysis.BindType(unqualifiedHead, written.TypeArgs, written.Location)) is { } bound
                       && ModuleAnalysis.SameType(bound, caseType))
                ? (new Symbol.Variant(union!, caseName), caseType)
                : null;
        }

        private bool ComparisonIsUnsupported(BoundType? subject)
        {
            var resolved = subject is null ? null : _analysis.ResolveBaseType(subject)?.Base;
            return resolved?.Identity switch
            {
                BoundTypeIdentity.BuiltIn builtIn =>
                    MatchPatternPolicyFunctions.RemediesFor(
                        MatchPatternPolicyFunctions.ClassOfType(builtIn.Name))
                        is not LiteralRemedy.Variants.LiteralOrComparison,
                BoundTypeIdentity.TypeParameter => false,
                null => false,
                _ => true,
            };
        }

        private void MatchComparisonPattern(SyntaxView comparison, string? op, SyntaxView? right, BoundType? subject)
        {
            var unsupported = ComparisonIsUnsupported(subject);
            if (right is not null)
                Operand(right, unsupported ? null : subject);
            _typed.RecordType(comparison, subject);
            if (!_deadArm && unsupported)
            {
                var guardOperator = HirReader.Orders(subject!, _analysis)
                    ? op ?? "=="
                    : "==";
                Hole(comparison, $"a comparison pattern orders numbers, and the subject is `{subject!.Name.Format()}`: "
                    + $"use a guard (`_ when … {guardOperator} …`) or a wildcard (`_`)",
                    DiagnosticCodes.LiteralPatternTypeMismatch);
            }
        }

        private void Pattern(SyntaxView pattern, BoundType? subject, ISet<SyntaxNode> binders, BoundSite? bodySite)
        {
            var start = _holes.Count;
            PatternOf(pattern, subject, binders, bodySite);
            if (_deadArm || subject is not { Identity: BoundTypeIdentity.TypeParameter } || !Tests(pattern, binders))
                return;
            for (var i = start; i < _holes.Count; i++)
                _followers.Add(_holes[i].Node.Node);
            Retract(start, _holes.Count);
            Hole(pattern, $"the pattern `{SyntaxSpelling.Spell(pattern)}` tests a `{subject.Name.Format()}`, and `{subject.Name.Format()}` is a type "
                + "parameter, which could stand for any type: match it with `_`", DiagnosticCodes.LiteralPatternTypeMismatch);
        }

        /// <summary>Whether <paramref name="pattern"/> is more than a name for the value, so it reads what the value's type
        /// declares.</summary>
        private static bool Tests(SyntaxView pattern, ISet<SyntaxNode> binders) => pattern switch
        {
            ParenthesizedPatternSyntax or ParenthesizedExpressionSyntax => false,
            WildcardPatternSyntax => false,
            NamePatternSyntax { Name: var name } => name != "_" && !binders.Contains(pattern.Node),
            NameExpressionSyntax { Name: var name } => name != "_" && !binders.Contains(pattern.Node),
            BoundCasePatternSyntax { Case: null or WildcardPatternSyntax, Arguments: null, Fields: null } => false,
            _ => true,
        };

        // A case with much of its own has its own method, to keep the stack of each level small (ADR-0104).
        private void PatternOf(SyntaxView pattern, BoundType? subject, ISet<SyntaxNode> binders, BoundSite? bodySite)
        {
            _typed.RecordPatternSlot(pattern, subject);
            switch (pattern)
            {
                case ParenthesizedPatternSyntax { Pattern: { } innerPat }:
                    Pattern(innerPat, subject, binders, bodySite);
                    _typed.RecordType(pattern, _typed.TypeOf(innerPat));
                    return;
                case ParenthesizedExpressionSyntax { Expression: { } innerExpr }:
                    Pattern(innerExpr, subject, binders, bodySite);
                    _typed.RecordType(pattern, _typed.TypeOf(innerExpr));
                    return;
                case ComparisonPatternSyntax comparison:
                    MatchComparisonPattern(comparison, comparison.Operator, comparison.Right, subject);
                    return;
                case BinaryPatternSyntax
                {
                    Left: WildcardPatternSyntax or NamePatternSyntax { Name: "_" } or NameExpressionSyntax { Name: "_" },
                    Operator: ("<" or "<=" or ">" or ">=") and var bpOp,
                    Right: var bpRight,
                } binaryComparison:
                    MatchComparisonPattern(binaryComparison, bpOp, bpRight, subject);
                    return;
                case BinaryExpressionSyntax
                {
                    Left: WildcardPatternSyntax or NameExpressionSyntax { Name: "_" },
                    Operator: ("<" or "<=" or ">" or ">=") and var beOp,
                    Right: var beRight,
                } exprComparison:
                    MatchComparisonPattern(exprComparison, beOp, beRight, subject);
                    return;
                case UnaryPatternSyntax { FoldedSignedLiteral: { Kind: var foldedKind } }:
                    MatchLiteralPattern(pattern, foldedKind, subject);
                    return;
                case BinaryExpressionSyntax or UnaryExpressionSyntax or BinaryPatternSyntax or UnaryPatternSyntax:
                    Operand(pattern, subject);
                    if (!_deadArm && NotConstant(pattern) is null && _typed.TypeOf(pattern) is { } constantType)
                        NeverMatches(pattern, constantType, subject);
                    return;
                case WildcardPatternSyntax or NameExpressionSyntax { Name: "_" } or NamePatternSyntax { Name: "_" }:
                    return;
                // A retired fact head `Case(x)` reads as `Case x`: the case, and `x` bound to its whole value.
                case CasePayloadPatternSyntax retired when RetiredFactBindings.WholeBinderOf(retired, _analysis) is { } name:
                    MatchWholeBinder(retired, retired.Target, name, subject, binders, bodySite);
                    return;
                case CallExpressionSyntax retired when RetiredFactBindings.WholeBinderOf(retired, _analysis) is { } name:
                    MatchWholeBinder(retired, retired.Target, name, subject, binders, bodySite);
                    return;
                case BoundCasePatternSyntax binding:
                    MatchBoundCase(binding, subject, binders, bodySite);
                    return;
                case NamePatternSyntax { Name: { } binderName } binder when binders.Contains(binder.Node):
                    MatchBinderPattern(binder, binderName, subject, bodySite);
                    return;
                case NameExpressionSyntax { Name: { } binderName } binder when binders.Contains(binder.Node):
                    MatchBinderPattern(binder, binderName, subject, bodySite);
                    return;
                case NamePatternSyntax or NameExpressionSyntax or CasePatternSyntax or QualifiedNameExpressionSyntax:
                    MatchNamedCase(pattern, subject, binders);
                    return;
                case LiteralPatternSyntax literalPat:
                    MatchLiteralPattern(literalPat, literalPat.LiteralKind, subject);
                    return;
                case LiteralExpressionSyntax literal:
                    MatchLiteralPattern(literal, literal.LiteralKind, subject);
                    return;
                case ListExpressionSyntax or ListPatternSyntax:
                    Operand(pattern, subject);
                    return;
                case ItExpressionSyntax or MemberAccessPatternSyntax or MemberAccessExpressionSyntax
                    or CallExpressionSyntax { Target: ItExpressionSyntax }:
                    NotAConstant(pattern);
                    return;
                case CasePayloadPatternSyntax { Target: CasePatternSyntax { Parts: [var calleeName], HeadTypeArguments.Count: 0 } callee } called
                    when _analysis.FunctionsByName.ContainsKey(calleeName)
                         && typer.ResolvePattern(callee, subject) is Symbol.Declaration
                         || typer.ResolvePattern(callee, subject) is Symbol.BuiltIn { Name: not "Some" } builtIn
                         && SymbolTable.IsBuiltInTypeName(builtIn.Name, includeErrorTypes: false):
                    RefuseCall(called, subject);
                    return;
                case CallExpressionSyntax { Target: NameExpressionSyntax { Name: { } calleeName } callee } called
                    when _analysis.FunctionsByName.ContainsKey(calleeName)
                         && typer.ResolvePattern(callee, subject) is Symbol.Declaration
                         || typer.ResolvePattern(callee, subject) is Symbol.BuiltIn { Name: not "Some" } builtIn
                         && SymbolTable.IsBuiltInTypeName(builtIn.Name, includeErrorTypes: false):
                    RefuseCall(called, subject);
                    return;
                case NonePatternSyntax or NoneExpressionSyntax:
                    _typed.RecordType(pattern, subject);
                    return;
                case CasePayloadPatternSyntax payloadCall:
                    MatchCasePayload(payloadCall, payloadCall.Target, payloadCall.Arguments, subject, binders, bodySite, boundName: null);
                    return;
                case CallExpressionSyntax call:
                    MatchCasePayload(call, call.Target, call.Arguments, subject, binders, bodySite, boundName: null);
                    return;
                case SomePatternSyntax somePat:
                    if (somePat.Value is { } somePatVal)
                        Pattern(somePatVal, OptionPayload(subject), binders, bodySite);
                    _typed.RecordType(somePat, subject);
                    return;
                case SomeExpressionSyntax some:
                    if (some.Value is { } someVal)
                        Pattern(someVal, OptionPayload(subject), binders, bodySite);
                    _typed.RecordType(some, subject);
                    return;
                case RecordPatternSyntax record:
                    MatchRecordPattern(record, record.Type, record.Type, record.Bare, record.Fields, subject, binders, bodySite);
                    return;
                case ConstructExpressionSyntax construct:
                    MatchRecordPattern(construct, construct.Type, construct.Type, construct.Bare, construct.Assignments, subject, binders, bodySite);
                    return;
                case TypeCasePatternSyntax typeCasePattern:
                    MatchTypeCase(typeCasePattern, subject);
                    return;
                default:
                    foreach (var child in SyntaxWalk.Children(pattern))
                        Pattern(child, subject, binders, bodySite);
                    _typed.RecordType(pattern, subject);
                    return;
            }
        }

        private void MatchWholeBinder(
            SyntaxView retired, SyntaxView? target, SyntaxView name, BoundType? subject, ISet<SyntaxNode> binders, BoundSite? bodySite)
        {
            if (target is not null)
                Pattern(target, subject, binders, bodySite);
            var held = target is not null ? CaseValueType(target, subject) : subject;
            var binderName = name switch { NamePatternSyntax p => p.Name, NameExpressionSyntax e => e.Name, _ => null } ?? "";
            _typed.RecordSymbol(name, new Symbol.ArmBinder(binderName, name.Node));
            _typed.RecordType(name, held);
            _typed.RecordType(retired, subject);
            if (held is null)
                Hole(name, $"the type of `{binderName}` cannot be inferred here");
        }

        private void MatchBoundCase(
            BoundCasePatternSyntax binding, BoundType? subject, ISet<SyntaxNode> binders, BoundSite? bodySite)
        {
            if (binding.Arguments is { } boundArgs)
            {
                MatchCasePayload(binding, binding.Case, boundArgs, subject, binders, bodySite, boundName: binding.Name);
            }
            else if (binding.Fields is { } boundFields)
            {
                var headType = binding.Case is TypeCasePatternSyntax tc ? tc.Type : null;
                var bare = binding.Case is null or WildcardPatternSyntax;
                MatchRecordPattern(binding, headType, binding.Case, bare, boundFields, subject, binders, bodySite);
            }
            else if (binding.Case is { } innerCase)
            {
                Pattern(innerCase, subject, binders, bodySite);
            }
            var held = binding.Case is { } c ? CaseValueType(c, subject) : subject;
            if (binding.Name is { } bindingName)
            {
                _typed.RecordSymbol(binding, new Symbol.ArmBinder(bindingName, binding.Node));
                _typed.RecordType(binding, held);
                if (held is null)
                    Hole(binding, $"the type of `{bindingName}` cannot be inferred here", at: binding.NameLocation);
            }
            else
            {
                _typed.RecordType(binding, subject);
            }
        }

        private void MatchNamedCase(SyntaxView pattern, BoundType? subject, ISet<SyntaxNode> binders)
        {
            if (typer.ResolvePattern(pattern, subject) is { } symbol)
            {
                _typed.RecordSymbol(pattern, symbol);
                _typed.RecordType(pattern, symbol is Symbol.Variant variant ? variant.Owner : subject);
            }
            else if (PatternQualifiedParts(pattern) is { Count: >= 2 } parts
                     && ImportSuggestions.UnimportedPatternHead(parts, pattern.Location, subjectKnown: subject is not null,
                         namesAValue: binders.Any(b => BinderNodeName(b) == parts[0])
                             || _current is { } typedAt && (typedAt.Types.ContainsKey(parts[0])
                                 || typedAt.BoundTypes.ContainsKey(parts[0])),
                         _analysis) is { } refusal)
                Hole(pattern, refusal, DiagnosticCodes.UndefinedSymbol);
            else if (PatternQualifiedParts(pattern) is not { Count: >= 2 } holderParts
                     || _analysis.EnumReadThroughAHolder(holderParts, subject) is null
                        && _analysis.CaseMemberReadOf(holderParts)?.Lacks is null)
                Hole(pattern, NamesALeftOutType(pattern) ? null : $"`{SyntaxSpelling.Spell(pattern)}` names nothing here");
        }

        private void RefuseCall(SyntaxView called, BoundType? subject)
        {
            var start = _holes.Count;
            Value(called, _patternEnv, subject);
            for (var i = start; i < _holes.Count; i++)
                _followers.Add(_holes[i].Node.Node);
            Retract(start, _holes.Count);
            NotAConstant(called);
        }

        private void MatchTypeCase(TypeCasePatternSyntax typeCasePattern, BoundType? subject)
        {
            if (typeCasePattern.Type is { } tcType && TypeCaseHead(tcType, subject) is { } named)
            {
                _typed.RecordSymbol(typeCasePattern, named.Case);
                _typed.RecordType(typeCasePattern, named.Case.Owner);
                _typed.RecordType(tcType, named.CaseType);
            }
            else if (typeCasePattern.Type is { } unknownType)
                Hole(typeCasePattern, subject is null ? null
                    : $"`{UnionCases.NameOf(unknownType)}` is no case of `{subject.Name.Format()}`, so the arm can never match",
                    DiagnosticCodes.UnknownVariantPattern);
        }

        private static IReadOnlyList<string>? PatternQualifiedParts(SyntaxView pattern) => pattern switch
        {
            CasePatternSyntax c => c.Parts,
            QualifiedNameExpressionSyntax q => q.Parts,
            _ => null,
        };

        private static string? BinderNodeName(SyntaxNode node) => SyntaxView.Of(node) switch
        {
            NamePatternSyntax p => p.Name,
            NameExpressionSyntax e => e.Name,
            BoundCasePatternSyntax bc => bc.Name,
            _ => null,
        };

        private void MatchBinderPattern(SyntaxView binder, string binderName, BoundType? subject, BoundSite? bodySite)
        {
            _typed.RecordSymbol(binder, new Symbol.ArmBinder(binderName, binder.Node));
            var binderType = BinderType(binderName, bodySite) ?? subject;
            // A binder over a subject that has no type has none where it is open.
            var follows = (binderType is null || UnfinishedWithin(binderType))
                && _binderSubjects.TryGetValue(binder.Node, out var source) && _untyped.Contains(source.Node);
            if (follows)
            {
                binderType = null;
                _untyped.Add(binder.Node);
                _typed.RecordRefusedPatternBinder(binder);
            }
            _typed.RecordType(binder, binderType);
            if (binderType is null)
                Hole(binder, follows ? null : $"the type of `{binderName}` cannot be inferred here");
        }

        private void MatchLiteralPattern(SyntaxView literal, LiteralKind kind, BoundType? subject)
        {
            var literalType = LiteralType(literal, kind, subject);
            _typed.RecordType(literal, literalType);
            if (literalType is null)
                Hole(literal, $"the type of `{SyntaxSpelling.Spell(literal)}` cannot be inferred here");
            else if (!_deadArm && ScalarMisfit(literalType, subject, literal))
                Hole(literal, $"the pattern `{SyntaxSpelling.Spell(literal)}` is `{literalType.Name.Format()}`, "
                    + $"and the position it matches is `{subject!.Name.Format()}`, so it can never match",
                    DiagnosticCodes.LiteralPatternTypeMismatch);
            else if (!_deadArm)
                NeverMatches(literal, literalType, subject);
        }

        private void NeverMatches(SyntaxView constant, BoundType type, BoundType? subject)
        {
            if (NoLiteralSpells(subject) is { } remedy)
                Hole(constant, $"the pattern `{SyntaxSpelling.Spell(constant)}` is `{type.Name.Format()}`, "
                    + $"and the position it matches is `{subject!.Name.Format()}`, "
                    + (IsAUnionOfTypes(subject)
                        ? "a union of types: a pattern matches one of its cases, not a value inside a case"
                        : "which no literal spells")
                    + $", so it can never match; {remedy}",
                    DiagnosticCodes.LiteralPatternTypeMismatch);
        }

        private void MatchCasePayload(
            SyntaxView call, SyntaxView? target, IReadOnlyList<SyntaxView> arguments,
            BoundType? subject, ISet<SyntaxNode> binders, BoundSite? bodySite, string? boundName)
        {
            var head = target is null
                ? null
                : target is TypeCasePatternSyntax { Type: { } genericType }
                    ? TypeCaseHead(genericType, subject)?.Case
                    : typer.ResolvePattern(target, subject);
            if (target is not null)
            {
                if (head is not null) _typed.RecordSymbol(target, head);
                else Hole(target, typer.UnboundHeadArgument(target) || NamesALeftOutType(target) ? null
                    : $"`{SyntaxSpelling.Spell(target)}` names nothing here");
            }
            if (head is Symbol.Variant variant && typer.IsTypeCase(variant))
            {
                void Follow(SyntaxView node)
                {
                    if ((node is NamePatternSyntax or NameExpressionSyntax) && binders.Contains(node.Node))
                    {
                        var name = node is NamePatternSyntax p ? p.Name : ((NameExpressionSyntax)node).Name;
                        if (name is not null) _typed.RecordSymbol(node, new Symbol.ArmBinder(name, node.Node));
                        _typed.RecordRefusedPatternBinder(node);
                    }
                    _followers.Add(node.Node);
                    foreach (var child in SyntaxWalk.Children(node))
                        Follow(child);
                }
                if (arguments is [var singleArg] && singleArg is NamePatternSyntax or NameExpressionSyntax && binders.Contains(singleArg.Node)
                    && _analysis.CaseTypeOf(variant.Owner, variant.Name, typer.InjectionScope) is { } held)
                {
                    var singleName = singleArg is NamePatternSyntax p ? p.Name : ((NameExpressionSyntax)singleArg).Name;
                    _typed.RecordPatternSlot(singleArg, held);
                    if (singleName is not null) _typed.RecordSymbol(singleArg, new Symbol.ArmBinder(singleName, singleArg.Node));
                    _typed.RecordType(singleArg, held);
                }
                else
                    foreach (var argument in arguments)
                        Follow(argument);
                Hole(call, PositionalTypeCaseMessage(target, arguments, variant, boundName), DiagnosticCodes.PositionalVariantArity);
                _ownCauses.Add(call);
                _typed.RecordType(call, subject);
                return;
            }
            var payload = PayloadTypes(head, subject);
            var argumentsStart = _holes.Count;
            for (var i = 0; i < arguments.Count; i++)
            {
                var field = payload is not null && i < payload.Count ? payload[i] : null;
                if (field is not null && arguments[i] is NamePatternSyntax { Name: { } pName } pBinder && binders.Contains(pBinder.Node))
                {
                    _typed.RecordPatternSlot(pBinder, field);
                    _typed.RecordSymbol(pBinder, new Symbol.ArmBinder(pName, pBinder.Node));
                    _typed.RecordType(pBinder, field);
                }
                else if (field is not null && arguments[i] is NameExpressionSyntax { Name: { } eName } eBinder && binders.Contains(eBinder.Node))
                {
                    _typed.RecordPatternSlot(eBinder, field);
                    _typed.RecordSymbol(eBinder, new Symbol.ArmBinder(eName, eBinder.Node));
                    _typed.RecordType(eBinder, field);
                }
                else Pattern(arguments[i], field, binders, bodySite);
            }
            if (head is null)
                for (var i = argumentsStart; i < _holes.Count; i++)
                {
                    if ((_holes[i].Node is NamePatternSyntax or NameExpressionSyntax) && binders.Contains(_holes[i].Node.Node))
                        _typed.RecordRefusedPatternBinder(_holes[i].Node);
                    _followers.Add(_holes[i].Node.Node);
                    _holes[i] = _holes[i] with { Message = null };
                }
            _typed.RecordType(call, subject);
        }

        private void MatchRecordPattern(
            SyntaxView pattern, TypeReferenceSyntax? headType, SyntaxView? headView, bool bare,
            IReadOnlyList<FieldAssignmentSyntax> assignments, BoundType? subject, ISet<SyntaxNode> binders, BoundSite? bodySite)
        {
            var headName = headType?.Name ?? (headView switch
            {
                CasePatternSyntax c => c.Name,
                NamePatternSyntax p => p.Name,
                NameExpressionSyntax e => e.Name,
                QualifiedNameExpressionSyntax q => string.Join(".", q.Parts),
                _ => null,
            });
            var headTypeArgCount = headType?.TypeArgs.Count ?? (headView switch
            {
                CasePatternSyntax c => c.HeadTypeArguments.Count,
                QualifiedNameExpressionSyntax q => q.HeadTypeArguments.Count,
                _ => 0,
            });
            var headLocation = headType?.Location ?? headView?.Location ?? pattern.Location;
            var genericCase = headType is { TypeArgs.Count: > 0 }
                ? GenericTypeCaseHead(headType, subject)?.Case
                : null;
            var asVariant = genericCase is not null
                || headTypeArgCount > 0 && headName is not null && headName.IndexOf('.') < 0
                ? genericCase
                : headName is null ? null : typer.ResolvePatternName(headName, subject) as Symbol.Variant;
            var writtenOwner = headType is not null
                ? _analysis.ConstructType(headType)
                : !bare && headName is not null
                    ? _analysis.ConstructType(headName, headLocation)
                    : null;
            var variantHead = writtenOwner is null
                || asVariant is not null && subject is not null
                   && _analysis.VariantDomainOf(subject, typer.InjectionScope)?.Declares(asVariant.Name) == true
                   && ModuleAnalysis.SameType(asVariant.Owner, _analysis.ResolveBaseType(subject)?.Base ?? subject)
                ? asVariant
                : null;
            var typeCase = variantHead is not null && typer.IsTypeCase(variantHead)
                ? _analysis.CaseTypeOf(variantHead.Owner, variantHead.Name, typer.InjectionScope)
                : null;
            var subjectBase = subject is null ? null : _analysis.ResolveBaseType(subject)?.Base;
            var writtenBase = writtenOwner is null ? null : _analysis.ResolveBaseType(writtenOwner)?.Base;
            var closedAggregate = typeCase is null && variantHead is null
                && subject is not null
                && writtenOwner is not null
                && headTypeArgCount == 0
                && subjectBase is not null
                && writtenBase is not null
                && subjectBase.Identity == writtenBase.Identity
                && _analysis.DeclarationOf(subjectBase)?.Declaration is RecordDeclarationSyntax
                && (_analysis.DeclarationOf(writtenOwner)?.Declaration is RecordDeclarationSyntax
                    || ModuleAnalysis.SameType(writtenBase, subjectBase))
                    ? subject
                    : null;
            var owner = typeCase ?? variantHead?.Owner ?? closedAggregate ?? writtenOwner ?? subject;
            var headMisfit = !_deadArm && variantHead is null
                && HeadMisfit(owner, subject, ScalarMemberPatterns.IsScalar(headName));
            var fieldsStart = _holes.Count;
            IReadOnlyList<VariantField>? fields = typeCase is not null
                ? _analysis.ResolvedDeclarationOf(typeCase)?.Declaration is RecordDeclarationSyntax recordDecl
                    ? [.. recordDecl.Fields.Select(VariantField.Of)]
                    : []
                : variantHead is not null
                ? _analysis.VariantDomainOf(variantHead.Owner, typer.InjectionScope)?.PayloadOf(variantHead.Name)
                : headType is not null ? _analysis.ConstructFields(headType)
                : !bare && headName is not null ? _analysis.ConstructFields(WrittenType.Simple(headName, headLocation))
                : null;
            var scalar = typeCase is null && variantHead is null
                ? ScalarMemberPatterns.ScalarOf(owner, _analysis)
                : null;
            var scalarResolution = scalar is not null && subject is not null
                ? _analysis.ResolveBaseType(subject)
                : null;
            // A destructure with no head is typed as its position.
            var scalarHeadFits = scalarResolution is not null
                && (bare
                    || writtenOwner is not null
                    && scalarResolution.AliasPath.Any(step =>
                        ModuleAnalysis.SameType(step, writtenOwner)));
            foreach (var assignment in assignments)
            {
                var name = assignment.Path.Count > 0 ? assignment.Path[0] : null;
                var segOwner = owner;
                var segName = name;
                var segScalar = scalar;
                var slot = name is null ? null
                    : scalar is not null
                        ? ScalarMemberPatterns.Reads(scalar, name)
                            ? ScalarMemberPatterns.MemberTypeOf(owner!, name, assignment.Location, _analysis)
                            : null
                    : typeCase is null && variantHead is null && owner is not null
                        && _analysis.DeclarationOf(
                            _analysis.ResolveBaseType(owner)?.Base ?? owner)?.Declaration
                            is RecordDeclarationSyntax
                        ? _analysis.MemberTypeOf(owner, name)
                    : typeCase is not null
                        ? _analysis.MemberTypeOf(_analysis.ResolveBaseType(typeCase)?.Base ?? typeCase, name)
                    : fields?.FirstOrDefault(f => f.Name == name) is { } field
                        ? _analysis.BindType(field.Type) is { } fieldType && owner is not null
                            ? _analysis.Instantiated(fieldType, owner)
                            : _analysis.BindType(field.Type)
                    : owner is null ? null : _analysis.MemberTypeOf(owner, name);
                for (var segIndex = 1; segIndex < assignment.Path.Count && slot is not null; segIndex++)
                {
                    segOwner = slot;
                    segName = assignment.Path[segIndex];
                    segScalar = ScalarMemberPatterns.ScalarOf(segOwner, _analysis);
                    slot = segScalar is not null
                        ? ScalarMemberPatterns.Reads(segScalar, segName)
                            ? ScalarMemberPatterns.MemberTypeOf(segOwner, segName, assignment.Location, _analysis)
                            : null
                        : _analysis.MemberTypeOf(segOwner, segName);
                }
                var undeclared = slot is null && segName is not null && segOwner is not null;
                var start = _holes.Count;
                if (assignment.Value is { } fieldVal)
                {
                    if (slot is not null && owner is not null && _analysis.GenericUnionOf(owner) is not null
                        && fieldVal is NamePatternSyntax { Name: { } pName } pBinder && binders.Contains(pBinder.Node))
                    {
                        _typed.RecordPatternSlot(pBinder, slot);
                        _typed.RecordSymbol(pBinder, new Symbol.ArmBinder(pName, pBinder.Node));
                        _typed.RecordType(pBinder, slot);
                    }
                    else if (slot is not null && owner is not null && _analysis.GenericUnionOf(owner) is not null
                        && fieldVal is NameExpressionSyntax { Name: { } eName } eBinder && binders.Contains(eBinder.Node))
                    {
                        _typed.RecordPatternSlot(eBinder, slot);
                        _typed.RecordSymbol(eBinder, new Symbol.ArmBinder(eName, eBinder.Node));
                        _typed.RecordType(eBinder, slot);
                    }
                    else
                        Pattern(fieldVal, slot, binders, bodySite);
                }
                if (undeclared)
                {
                    for (var i = start; i < _holes.Count; i++)
                        _followers.Add(_holes[i].Node.Node);
                    Retract(start, _holes.Count);
                    if (segScalar is not null)
                        Hole(assignment, ScalarMemberPatterns.Refusal(segScalar, segName!),
                            ScalarMemberPatterns.TakesArguments(segScalar, segName!)
                                ? DiagnosticCodes.IntrinsicCallTypeMismatch
                                : DiagnosticCodes.UndeclaredMember);
                    else
                        Hole(assignment, CasesFieldRefusal(segOwner!, segName!)
                            ?? $"`{segOwner!.Name.Head}` declares no field `{segName}` to match",
                            DiagnosticCodes.UndeclaredMember);
                }
            }
            var headNode = (SyntaxView?)headType ?? headView ?? pattern;
            var headSpelled = headType?.Format() ?? (headView is not null ? SyntaxSpelling.Spell(headView) : "");
            if (headMisfit)
            {
                for (var i = fieldsStart; i < _holes.Count; i++)
                    _followers.Add(_holes[i].Node.Node);
                Retract(fieldsStart, _holes.Count);
                Hole(headNode, HeadMisfitMessage(headSpelled, owner!, subject!),
                    DiagnosticCodes.DeclaredTypeMismatch);
            }
            else if (scalar is not null && !scalarHeadFits && subject is not null)
            {
                if (!_deadArm)
                    Hole(headNode, $"the arm head `{headSpelled}` is not the subject's type "
                        + $"`{subject.Name.Format()}`, so it can never match",
                        DiagnosticCodes.DeclaredTypeMismatch);
            }
            else if (scalar is not null && scalarResolution is not null)
            {
                _typed.RecordScalarPattern(pattern,
                    new BoundFacts.ScalarPatternMeaning(
                        scalarResolution.Base, subject!, scalarResolution.AliasPath));
            }
            if (typeCase is not null)
            {
                if (headType is not null) _typed.RecordSymbol(headType, variantHead!);
                if (headView is not null && !headView.Equals(headType)) _typed.RecordSymbol(headView, variantHead!);
            }
            else if (variantHead is not null && headView is not null && !headView.Equals(headType))
            {
                _typed.RecordSymbol(headView, variantHead);
            }
            if (headType is not null) _typed.RecordType(headType, owner);
            if (headView is not null && !headView.Equals(headType)) _typed.RecordType(headView, owner);
            _typed.RecordType(pattern, typeCase is not null ? variantHead!.Owner : owner);
        }

        private (string Code, string Message)? SiblingSlotMisfit(BoundType type, BoundType slot, SyntaxView node,
            bool aliasConstructor = false)
        {
            if (_typed.IsOperand(node) || typer._equalityComparisons.Contains(node) || LandsPartByPart(node)
                || ConversionLattice.Siblings(type, slot, _analysis) is not { } pair)
                return null;
            if (!aliasConstructor && !_functionArguments.Contains(node)
                && _analysis.ResolveBaseType(type)?.Base is { TypeArguments.Count: 0 } sourceBase
                && _analysis.ResolveBaseType(slot)?.Base is { TypeArguments.Count: 0 } targetBase
                && ConversionLattice.IsNumeric(sourceBase.Name.Head) && ConversionLattice.IsNumeric(targetBase.Name.Head)
                && ConversionLattice.Between(sourceBase, targetBase, _analysis) is not null)
                return null;
            var (_, targetName) = TypeProse.Spellings(type, slot);
            var (sourceAlias, targetAlias) = TypeProse.Spellings(pair.Value, pair.Slot);
            return (_functionArguments.Contains(node) ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.DeclaredTypeMismatch,
                $"`{SyntaxSpelling.Spell(node)}` cannot land at `{targetName}`: sibling aliases "
                + $"`{sourceAlias}` and `{targetAlias}` never coerce to each other");
        }

        private static bool LandsPartByPart(SyntaxView node) =>
            node is SomeExpressionSyntax or TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax
                or VerifyFactSequenceSyntax
            || ListBuilders.Builds(node);

        private string? ContainerSlotMisfit(BoundType type, BoundType slot, SyntaxView node)
        {
            if (_typed.IsOperand(node) || typer._rowComparisons.Contains(node)
                || typer._rejectionTargets.Contains(node) || ResultFlow.Branches(node)
                || ConversionLattice.ContainerKindClash(type, slot, _analysis) is not { } clash)
                return null;
            var where = typer.SourceOf(node) is { } source ? $"here by {source}" : "here";
            return $"A value of type `{type.Name.Format()}` cannot fill the `{slot.Name.Format()}` slot required {where}: "
                + $"`{clash.Value.Name.Format()}` and `{clash.Slot.Name.Format()}` have incompatible kinds. "
                + $"Pass a value of type `{slot.Name.Format()}`.";
        }

        private (string Code, string Message)? ScalarSlotMisfit(BoundType type, BoundType slot, SyntaxView node)
        {
            if (type.TypeArguments.Count > 0 || slot.TypeArguments.Count > 0
                || _analysis.ResolveBaseType(type)?.Base is not { Identity: BoundTypeIdentity.BuiltIn value, TypeArguments.Count: 0 } valueBase
                || _analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn held, TypeArguments.Count: 0 } slotBase)
                return null;
            var numeric = ConversionLattice.IsNumeric(value.Name);
            var numericSlot = ConversionLattice.IsNumeric(held.Name);
            var rowChecksScalarPair = IsScalar(value.Name) && IsScalar(held.Name);
            // The slot rule reports two built-in types.
            var entersAlias = type.Identity is not BoundTypeIdentity.BuiltIn || slot.Identity is not BoundTypeIdentity.BuiltIn;
            if (!rowChecksScalarPair && !((numeric || value.Name == "Boolean" || entersAlias)
                    && ConversionLattice.Governs(value.Name, held.Name)))
                return null;
            if (typer._rowComparisons.Contains(node)
                && (node.Equals(typer._root)
                    ? !rowChecksScalarPair || numeric && numericSlot
                    : numeric && !rowChecksScalarPair))
                return null;
            // The row rule reports two built-in types.
            if (rowChecksScalarPair && typer._rowSlots.Contains(node) && !(numeric && numericSlot)
                && type.Identity is BoundTypeIdentity.BuiltIn && slot.Identity is BoundTypeIdentity.BuiltIn)
                return null;
            var spelled = SyntaxSpelling.Spell(node);
            if (ConversionLattice.Between(valueBase, slotBase, _analysis) is not null)
            {
                return _analysis.DeclarationOf(type) is { Declaration: TypeAliasDeclarationSyntax }
                    && _analysis.DeclarationOf(slot) is { Declaration: TypeAliasDeclarationSyntax }
                    && ConversionLattice.Between(type, slot, _analysis) is null
                    ? (DiagnosticCodes.DeclaredTypeMismatch,
                        $"`{spelled}` is `{type.Name.Format()}`, and this slot is `{slot.Name.Format()}`: "
                        + "an alias converts to its base, never to another alias")
                    : null;
            }
            if (numeric && numericSlot && _patternOperands.Contains(node))
                return (DiagnosticCodes.LiteralPatternTypeMismatch,
                    $"`{spelled}` is `{type.Name.Format()}`, and this pattern compares "
                    + (held.Name == "Integer" ? "a whole number" : $"a `{slot.Name.Format()}`")
                    + ": compare in a guard (`_ when …`)");
            return value.Name == "Decimal" && held.Name == "Integer"
                ? (DiagnosticCodes.DivisionResultRequiresExactConversion,
                    $"`{spelled}` is `Decimal`, and this slot is `{slot.Name.Format()}`, a whole number; "
                    + "use `.toIntegerExact()` after selecting any required rounding grid")
                : (DiagnosticCodes.ScalarSlotTypeMismatch,
                    $"`{spelled}` is `{type.Name.Format()}`, and this slot is `{slot.Name.Format()}`, which it does not convert to"
                    + (numeric && numericSlot
                        ? ": " + TypeProse.Remedy(value.Name, held.Name) : ""));
        }

        private (string Code, string Message)? PayloadSlotMisfit(BoundType type, BoundType slot, SyntaxView node)
        {
            if (!_payloadSlots.TryGetValue(node, out var source)
                || ConversionLattice.Between(type, slot, _analysis) is not null
                || ConversionLattice.StoredLandsThroughAliases(type, slot, _analysis, resultArms: false))
                return null;
            var lead = $"A value of type `{type.Name.Format()}` cannot fill the `{slot.Name.Format()}` slot required here by {source}: ";
            if (ConversionLattice.KindClash(type, slot, _analysis) is { } clash)
                return clash == ConversionLattice.Clash.NotAnOption
                    ? (_analysis.ResolveBaseType(type)?.Base is { } valueBase && ConversionLattice.IsDeclaredKind(valueBase, _analysis)
                            ? DiagnosticCodes.DeclaredTypeMismatch
                            : DiagnosticCodes.ScalarSlotTypeMismatch,
                        lead + $"`{type.Name.Format()}` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it.")
                    : (DiagnosticCodes.DeclaredTypeMismatch,
                        lead + TypeProse.KindClash(clash)
                        + $"Pass a value of type `{slot.Name.Format()}`.");
            if (_analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn } given
                && _analysis.ResolveBaseType(slot)?.Base is { Identity: BoundTypeIdentity.BuiltIn } taken
                && ConversionLattice.IsStoredContainer(given) != ConversionLattice.IsStoredContainer(taken))
                return (DiagnosticCodes.ScalarSlotTypeMismatch,
                    lead + "one holds other values and the other does not, and neither converts to the other. "
                    + $"Pass a value of type `{slot.Name.Format()}`.");
            // The slot rule judges each value written in the container.
            if (!(node is SomeExpressionSyntax || ListBuilders.Builds(node))
                && _analysis.ResolveBaseType(type)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Set" or "Option" }, TypeArguments.Count: > 0 } valueContainer
                && _analysis.ResolveBaseType(slot)?.Base is { TypeArguments.Count: > 0 } slotContainer
                && valueContainer.Identity == slotContainer.Identity)
                return (DiagnosticCodes.GenericTypeArgumentMismatch,
                    lead + "its type arguments do not permit this stored container landing. "
                    + $"Pass a value of type `{slot.Name.Format()}`.");
            return null;
        }

        private (string Code, string Message)? DeclaredSlotMisfit(BoundType type, BoundType slot, SyntaxView node)
        {
            if (_typed.IsOperand(node) || typer._equalityComparisons.Contains(node) || typer._rejectionTargets.Contains(node)
                || node is SomeExpressionSyntax or TernaryExpressionSyntax or MatchExpressionSyntax or TableExpressionSyntax or BlockSyntax
                    or VerifyFactSequenceSyntax
                || ListBuilders.Builds(node)
                || ConversionLattice.Between(type, slot, _analysis) is not null
                || ConversionLattice.Judge(type, slot, _analysis) is not { } mismatch)
                return null;
            type = _analysis.AtItsUnion(type);
            var arguments = mismatch.Kind == ConversionLattice.Misfit.TypeArguments;
            if (arguments && ConversionLattice.StoredLands(type, slot, _analysis))
                return null;
            var (valueName, slotName) = TypeProse.Spellings(type, slot);
            var where = typer.SourceOf(node) is { } source ? $"here by {source}" : "here";
            var lead = $"A value of type `{valueName}` cannot fill the `{slotName}` slot required {where}: "
                + (arguments ? TypeProse.ArgumentReason(mismatch, type, slot, _analysis) : TypeProse.Reason(mismatch, "its"))
                + ". ";
            return mismatch.Kind == ConversionLattice.Misfit.TypeArguments
                ? (DiagnosticCodes.GenericTypeArgumentMismatch,
                    lead + $"Build the value as a `{slotName}`, or declare the slot as `{valueName}`.")
                : (DiagnosticCodes.DeclaredTypeMismatch,
                    lead + $"Pass a value of type `{slotName}`, or declare the slot as `{valueName}`.");
        }

        private string? AmbiguousCase(BoundType type, BoundType slot)
        {
            if (ModuleAnalysis.SameType(type, slot)
                || ConversionLattice.TypeCaseFit(type, slot, _analysis) is not
                    { Fit: Analysis.ConversionLatticePolicy.CaseFit.Variants.Ambiguous, Cases: var cases })
                return null;
            var union = (_analysis.ResolveBaseType(slot)?.Base ?? slot).Name.Head;
            var names = cases.Select(c => $"`{c.Case}`").ToList();
            return $"a `{type.Name.Format()}` converts to {names.Count} cases of `{union}`, "
                + $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}, and is the type of none of them, "
                + $"so nothing picks one: write the case, `{union}.{cases[0].Case}(…)`";
        }

        private static bool IsScalar(string name) =>
            name is "Integer" or "Decimal" or "Rational" or "String" or "Boolean";

        private bool ScalarMisfit(BoundType literal, BoundType? subject, SyntaxView node) =>
            subject is not null && !ReferenceEquals(literal, subject)
            && _analysis.ResolveBaseType(subject)?.Base is { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
            && literal.Identity is BoundTypeIdentity.BuiltIn
            && ConversionLattice.Between(literal, subject, _analysis) is null;

        private const string Wildcard = "write `_`, which matches any value at this position and so broadens the arm";

        private string? NoLiteralSpells(BoundType? subject)
        {
            if (subject is null || _analysis.ResolveBaseType(subject)?.Base is not { } position)
                return null;
            var cases = position.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }
                || _analysis.DeclarationOf(position)?.Declaration is UnionDeclarationSyntax or EnumDeclarationSyntax or ErrorDeclarationSyntax;
            if (cases)
                return $"match a case of `{subject.Name.Format()}`, or {Wildcard}";
            return position.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Result" } ? Wildcard : null;
        }

        private bool IsAUnionOfTypes(BoundType subject)
        {
            if (_analysis.ResolveBaseType(subject)?.Base is not { } position
                || _analysis.VariantDomainOf(position, typer.InjectionScope) is not { } domain)
                return false;
            return domain.HasTypeCases;
        }

        private string? CasesFieldRefusal(BoundType owner, string name)
        {
            var resolved = _analysis.ResolveBaseType(owner)?.Base ?? owner;
            var kind = _analysis.DeclarationOf(resolved)?.Declaration switch
            {
                UnionDeclarationSyntax => "a union",
                ErrorDeclarationSyntax => "an error",
                EnumDeclarationSyntax => "an enum",
                _ => null,
            };
            if (kind is null)
                return null;
            var spelled = owner.Name.Head;
            var domain = _analysis.VariantDomainOf(resolved, typer.InjectionScope);
            var held = domain is not null && domain.EffectiveVariants.Any(variant =>
                variant.Fields.Any(field => string.Equals(field.Name, name, StringComparison.Ordinal))
                || domain.TypeCaseOf(variant.Name) is not null
                && _analysis.CaseTypeOf(resolved, variant.Name, typer.InjectionScope) is { } caseType
                && _analysis.MemberTypeOf(caseType, name) is not null);
            return held
                ? $"`{spelled}` is {kind}, so this position has no field `{name}` to read directly; "
                  + $"match a case of `{spelled}` that holds `{name}` first, and read `{name}` in that case's pattern"
                : $"`{spelled}` is {kind}, and no case of it holds a field `{name}` to match";
        }

        private string HeadMisfitMessage(string spelled, BoundType head, BoundType position)
        {
            var at = position.Name.Format();
            if (string.Equals(spelled, at, StringComparison.Ordinal))
                (spelled, at) = TypeProse.Spellings(head, position);
            if (_analysis.ResolveBaseType(head)?.Base is not { } headBase
                || _analysis.DeclarationOf(headBase) is not { Declaration: RecordDeclarationSyntax })
                return $"the arm head `{spelled}` is not the subject's type `{at}`, so it can never match";
            if (_analysis.DeclarationOf(_analysis.ResolveBaseType(position)?.Base ?? position) is { Declaration: RecordDeclarationSyntax })
                return $"the arm head `{spelled}` is not the type of the position it matches, `{at}`, so it can never match; {Wildcard}";
            return $"the arm head `{spelled}` names a record, and the position it matches is `{at}`, "
                + $"which is not a record, so it can never match; {Wildcard}";
        }

        private string PositionalTypeCaseMessage(SyntaxView? target, IReadOnlyList<SyntaxView> arguments, Symbol.Variant variant, string? boundName)
        {
            var head = target is TypeCasePatternSyntax { Type: { } genericType }
                ? UnionCases.NameOf(genericType)
                : SyntaxSpelling.Spell(target);
            var name = boundName
                ?? (arguments is [NamePatternSyntax { Name: [>= 'a' and <= 'z', ..] } pBinder] ? pBinder.Name
                    : arguments is [NameExpressionSyntax { Name: [>= 'a' and <= 'z', ..] } eBinder] ? eBinder.Name
                    : char.ToLowerInvariant(variant.Name[0]).ToString());
            var record = _analysis.CaseTypeOf(variant.Owner, variant.Name, typer.InjectionScope) is { } caseType
                && _analysis.DeclarationOf(_analysis.ResolveBaseType(caseType)?.Base ?? caseType)
                    is { Declaration: RecordDeclarationSyntax };
            return $"`{head}` is a type case of `{variant.Owner.Name.Format()}`, and a type case has no positional pattern; "
                + $"write `{head} {name}` to bind its value, "
                + (record ? $"`{head} {{ … }}` to match its fields, " : "")
                + $"or `{head} {name} when …` to test it";
        }

        private bool HeadMisfit(BoundType? head, BoundType? subject, bool compareScalars)
        {
            if (head is null || subject is null
                || _analysis.ResolveBaseType(head)?.Base is not { } headBase
                || _analysis.ResolveBaseType(subject)?.Base is not { } subjectBase)
                return false;
            var headScalar = ScalarMemberPatterns.ScalarOf(headBase, _analysis);
            var subjectScalar = ScalarMemberPatterns.ScalarOf(subjectBase, _analysis);
            if (compareScalars && headScalar is not null && subjectScalar is not null)
                return !string.Equals(headScalar, subjectScalar, StringComparison.Ordinal);
            if (_analysis.DeclarationOf(headBase) is not { Declaration: RecordDeclarationSyntax })
                return false;
            return _analysis.DeclarationOf(subjectBase) is { Declaration: RecordDeclarationSyntax }
                ? !ModuleAnalysis.SameType(headBase, subjectBase)
                : subjectBase.Identity is BoundTypeIdentity.BuiltIn;
        }

        private void Operand(SyntaxView operand, BoundType? subject)
        {
            var start = _holes.Count;
            _patternOperands.Add(Unwrap(operand));
            Value(operand, _patternEnv, subject);
            if (NotConstant(operand) is not { } part)
                return;
            if (part is ItExpressionSyntax or CallExpressionSyntax { Target: ItExpressionSyntax })
                for (var i = _holes.Count - 1; i >= start; i--)
                    if (_holes[i].Node.Equals(part) || Beneath(part, _holes[i].Node))
                    {
                        _followers.Add(_holes[i].Node.Node);
                        Retract(i, i + 1);
                    }
            NotAConstant(part);

            static bool Beneath(SyntaxView holder, SyntaxView node) =>
                SyntaxWalk.Children(holder).Any(child => child.Equals(node) || Beneath(child, node));
        }

        private readonly HashSet<SyntaxView> _patternOperands = [];

        private void NotAConstant(SyntaxView part)
        {
            if (!_deadArm)
                Hole(part, $"a pattern compares with a constant, and `{SyntaxSpelling.Spell(part)}` is not one",
                    DiagnosticCodes.PatternOperandNotConstant);
        }

        private SyntaxView? NotConstant(SyntaxView node)
        {
            var current = Unwrap(node);
            return current switch
            {
                LiteralExpressionSyntax or LiteralPatternSyntax => null,
                UnaryPatternSyntax { FoldedSignedLiteral: not null } => null,
                UnaryExpressionSyntax { Operand: { } op } => NotConstant(op),
                UnaryPatternSyntax { Operand: { } op } => NotConstant(op),
                BinaryExpressionSyntax { Left: { } l, Right: { } r } => NotConstant(l) ?? NotConstant(r),
                BinaryPatternSyntax { Left: { } l, Right: { } r } => NotConstant(l) ?? NotConstant(r),
                NameExpressionSyntax or QualifiedNameExpressionSyntax or NamePatternSyntax or CasePatternSyntax
                    when _typed.SymbolOf(current) is Symbol.Variant => null,
                NameExpressionSyntax or QualifiedNameExpressionSyntax
                    when _typed.SymbolOf(current) is Symbol.Declaration declaration
                        && typer.ConstantNamed(declaration.Module, declaration.Name) is not null => null,
                // A list is no constant; name the element that is not one either.
                ListExpressionSyntax list => list.Elements.Select(NotConstant).FirstOrDefault(part => part is not null) ?? list,
                ListPatternSyntax listPat => listPat.Elements.Select(NotConstant).FirstOrDefault(part => part is not null) ?? listPat,
                VerifyFactSequenceSyntax seq => seq.Elements.Select(NotConstant).FirstOrDefault(part => part is not null) ?? seq,
                _ => current,
            };
        }

        private BoundType? CaseValueType(SyntaxView matched, BoundType? subject)
        {
            switch (Unwrap(matched))
            {
                case WildcardPatternSyntax or NameExpressionSyntax { Name: "_" } or NamePatternSyntax { Name: "_" }
                    or SomeExpressionSyntax or SomePatternSyntax or NoneExpressionSyntax or NonePatternSyntax
                    or ConstructExpressionSyntax { Bare: true } or RecordPatternSyntax { Bare: true }:
                    return subject;
                case ConstructExpressionSyntax { Type: { TypeArgs.Count: > 0 } generic }
                    when GenericTypeCaseHead(generic, subject) is { } named:
                    return named.CaseType ?? named.Case.Owner;
                case RecordPatternSyntax { Type: { TypeArgs.Count: > 0 } generic }
                    when GenericTypeCaseHead(generic, subject) is { } named:
                    return named.CaseType ?? named.Case.Owner;
                case TypeCasePatternSyntax { Type: { TypeArgs.Count: > 0 } generic }
                    when TypeCaseHead(generic, subject) is { } named:
                    return named.CaseType ?? named.Case.Owner;
            }
            Symbol? symbol;
            if (matched is ConstructExpressionSyntax { Type.Name: { } ctorName })
            {
                symbol = typer.ResolvePatternName(ctorName, subject);
            }
            else if (matched is RecordPatternSyntax { Type.Name: { } recName })
            {
                symbol = typer.ResolvePatternName(recName, subject);
            }
            else
            {
                var head = matched switch
                {
                    CallExpressionSyntax { Target: { } t } => t,
                    CasePayloadPatternSyntax { Target: { } t } => t,
                    _ => matched,
                };
                symbol = _typed.SymbolOf(head) ?? typer.ResolvePattern(head, subject);
            }
            return symbol is Symbol.Variant variant
                ? _analysis.CaseTypeOf(variant.Owner, variant.Name, typer.InjectionScope) ?? variant.Owner
                : _typed.TypeOf(matched) ?? subject;
        }

        private BoundType? BinderType(string name, BoundSite? site)
        {
            if (site is not { } bound) return null;
            if (bound.BoundTypes.TryGetValue(name, out var type)) return type;
            return bound.Types.TryGetValue(name, out var declared) ? _analysis.BindType(declared) : null;
        }

        private List<BoundType?>? PayloadTypes(Symbol? head, BoundType? subject)
        {
            if (head is Symbol.BuiltIn { Name: "Some" })
                return [OptionPayload(subject)];
            if (head is not Symbol.Variant variant) return null;
            var domain = _analysis.VariantDomainOf(variant.Owner, typer.InjectionScope);
            var fields = domain?.PayloadOf(variant.Name);
            return fields?.Select(f => _analysis.BindType(f.Type) is { } field
                ? _analysis.Instantiated(field, variant.Owner)
                : null).ToList();
        }

        private BoundType? OptionPayload(BoundType? subject) =>
            subject is not null && _analysis.ResolveBaseType(subject)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments.Count: 1 } option
                ? option.TypeArguments[0]
                : null;

        private BoundType? LiteralType(SyntaxView literal, LiteralKind kind, BoundType? subject)
        {
            if (subject is not null
                && _analysis.ResolveBaseType(subject)?.Base.Name.Head is { } baseName
                && HirReader.LiteralSpellsBase(kind, baseName))
                return subject;
            return typer.Reader.Synthesize(literal, EmptyScope, EmptyTypes, null, _analysis);
        }

        private BoundType? ConstantType(SyntaxView node) => Unwrap(node) switch
        {
            LiteralExpressionSyntax { LiteralKind: not LiteralKind.None and var kind } lit => LiteralType(lit, kind, null),
            LiteralPatternSyntax { LiteralKind: not LiteralKind.None and var kind } litPat => LiteralType(litPat, kind, null),
            UnaryPatternSyntax { FoldedSignedLiteral: { Kind: not LiteralKind.None and var kind } } folded => LiteralType(folded, kind, null),
            _ => null,
        };

        private BoundType Boolean(SyntaxView at) => _analysis.BuiltInType("Boolean", at.Location);

        private BoundType Condition(SyntaxView node, string clause)
        {
            typer._conditions[node] = clause;
            return Boolean(node);
        }

        private BoundType? Argument(BoundType? slot, string container, int index, int arity) =>
            slot is not null && _analysis.ResolveBaseType(slot)?.Base is
                { Identity: BoundTypeIdentity.BuiltIn { Name: var name }, TypeArguments: var arguments }
            && string.Equals(name, container, StringComparison.Ordinal) && arguments.Count == arity
                ? arguments[index]
                : null;

        private bool IsBuiltIn(BoundType type, string name) =>
            _analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn builtIn
            && string.Equals(builtIn.Name, name, StringComparison.Ordinal);

        private static bool SameDeclaration(BoundType? constructed, BoundType expected) =>
            constructed is not null
            && constructed.Identity == expected.Identity;
    }


    private Symbol? Resolve(
        SyntaxView name, ImmutableDictionary<string, Symbol> env, BoundSite? site, BoundType? expected)
    {
        Symbol? ResolveUnqualified(string idName)
        {
            if (env.TryGetValue(idName, out var bound))
                return SubjectMemberReading(idName, bound, expected) is { Variant: { } slotCase, Fits: false }
                    ? slotCase
                    : bound;
            if (site is { } here && here.Binders.Contains(idName)) return new Symbol.Parameter(idName);
            if (VariantOf(idName, expected) is { } variant) return variant;
            return ConstantSymbol(idName) ?? DeclarationNamed(idName);
        }

        return name switch
        {
            // The state graph reads a bare target as a state, so a field of the host with that name does not hide it.
            NameExpressionSyntax { Name: { } idName } id when expected is not null && _targetNames.Contains(id)
                && SlotState(idName, expected) is { } state => state,
            NameExpressionSyntax { Name: { } idName } => ResolveUnqualified(idName),
            NamePatternSyntax { Name: { } idName } => ResolveUnqualified(idName),
            CasePatternSyntax { Parts: [var idName], HeadTypeArguments.Count: 0 } => ResolveUnqualified(idName),
            QualifiedNameExpressionSyntax path =>
                Spelled(path.Parts, path.HeadTypeArguments, path.Location, OwnerQualifiedVariant(path.Parts, expected)
                    ?? SlotVariant(path.Parts, ValueHead(path.Parts, env, site) ? null : expected)
                    ?? ColorColorStatic(path.Parts, site) ?? GuardedRead(path, ResolvePath(path.Parts, env, site), env, site)),
            CasePatternSyntax { Parts.Count: >= 2 } casePath =>
                Spelled(casePath.Parts, casePath.HeadTypeArguments, casePath.Location, OwnerQualifiedVariant(casePath.Parts, expected)
                    ?? SlotVariant(casePath.Parts, ValueHead(casePath.Parts, env, site) ? null : expected)
                    ?? ColorColorStatic(casePath.Parts, site) ?? ResolvePath(casePath.Parts, env, site)),
            _ => null,
        };
    }

    private Symbol? ResolveCallee(
        SyntaxView target, ImmutableDictionary<string, Symbol> env, BoundSite? site, BoundType? expected) =>
        target switch
        {
            NameExpressionSyntax { Name: "Some" } => new Symbol.BuiltIn("Some"),
            NameExpressionSyntax { Name: { } idName } id when expected is not null && _targetCalls.TryGetValue(id, out var targetCall)
                && TransitionTargets.ConstructsState(
                    targetCall, name => SlotState(name, expected) is not null,
                    _moduleQualifiers ??= ImportBindings.ModuleQualifiers(_module)) =>
                SlotState(idName, expected),
            NameExpressionSyntax { Name: { } idName } when expected is not null && FunctionSymbol(idName) is null
                && _analysis.AliasCall(target, site?.Binders) is null
                && VariantOf(idName, expected) is Symbol.Variant slotted && !IsTypeCase(slotted) => slotted,
            // No value in scope can be called, so a field does not hide a function or a case that shares its name.
            NameExpressionSyntax { Name: { } idName } => FunctionSymbol(idName) ?? DeclarationNamed(idName) ?? VariantOf(idName, null)
                ?? (env.TryGetValue(idName, out var bound) ? bound : null),
            QualifiedNameExpressionSyntax path => AtSubjectInstance(Spelled(path.Parts, path.HeadTypeArguments, path.Location,
                OwnerQualifiedVariant(path.Parts, expected)
                ?? SlotVariant(path.Parts, ValueHead(path.Parts, env, site) ? null : expected)
                ?? ColorColorStatic(path.Parts, site)
                ?? CaseReceiver(path, GuardedRead(path, ResolvePath(path.Parts, env, site), env, site), env, site)),
                ValueHead(path.Parts, env, site) ? null : expected)
                ?? HiddenQualifiedFunction(path.Parts),
            _ => null,
        };

    private Symbol? Spelled(
        IReadOnlyList<string> parts, IReadOnlyList<TypeReferenceSyntax> headTypeArguments, SourceLocation location, Symbol? symbol)
    {
        if (headTypeArguments.Count == 0) return symbol;
        if (symbol is not Symbol.Variant variant
            || _analysis.GenericUnionOf(variant.Owner) is not { } generic
            || generic.Parameters.Count != headTypeArguments.Count
            || _analysis.BindType(
                    string.Join(".", parts.Take(parts.Count - 1)), headTypeArguments, location)
                is not { } spelled
            || _analysis.ResolveBaseType(spelled)?.Base is not { } instance
            || instance.Identity != (_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner).Identity)
            return null;
        return new Symbol.Variant(instance, variant.Name);
    }

    private bool UnboundHeadArgument(SyntaxView node) => node switch
    {
        QualifiedNameExpressionSyntax path => path.HeadTypeArguments.Any(argument => _analysis.BindType(argument) is null),
        CasePatternSyntax path => path.HeadTypeArguments.Any(argument => _analysis.BindType(argument) is null),
        _ => false,
    };

    /// <summary>The type of the member that <paramref name="path"/> reads off a value of <paramref name="type"/> in an
    /// <c>is { … }</c> expectation; null when a segment names no member.</summary>
    internal static BoundType? ExpectedFieldType(
        BoundType type, IReadOnlyList<string> path, SourceLocation location, ModuleAnalysis analysis)
    {
        BoundType? member = type;
        for (var i = 0; i < path.Count && member is not null; i++)
            member = analysis.MemberTypeOf(member, path[i])
                ?? HirReader.AliasValue(member, path[i], analysis)
                ?? ScalarMemberPatterns.MemberTypeOf(member, path[i], location, analysis)
                ?? (IntrinsicMemberCalls.UniversalProjection(path[i]) && !analysis.IsRecord(member) ? analysis.BuiltInType("String", location) : null);
        return member;
    }

    private static bool ValueHead(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env, BoundSite? site) =>
        parts.Count > 0 && (env.ContainsKey(parts[0]) || site is { } here
            && (here.Types.ContainsKey(parts[0]) || here.BoundTypes.ContainsKey(parts[0]) || here.Binders.Contains(parts[0])));

    private Symbol? ResolvePattern(SyntaxView pattern, BoundType? subject) =>
        pattern switch
        {
            NameExpressionSyntax { Name: "Some" } or NamePatternSyntax { Name: "Some" }
                or CasePatternSyntax { Parts: ["Some"], HeadTypeArguments.Count: 0 } => new Symbol.BuiltIn("Some"),
            NameExpressionSyntax { Name: { } name } => VariantOf(name, subject) ?? DeclarationNamed(name),
            NamePatternSyntax { Name: { } name } => VariantOf(name, subject) ?? DeclarationNamed(name),
            CasePatternSyntax { Parts: [var name], HeadTypeArguments.Count: 0 } => VariantOf(name, subject) ?? DeclarationNamed(name),
            QualifiedNameExpressionSyntax path => AtSubjectInstance(Spelled(path.Parts, path.HeadTypeArguments, path.Location,
                OwnerQualifiedVariant(path.Parts, subject)
                ?? SlotVariant(path.Parts, subject) ?? RejectionHolderInAPattern(path.Parts)
                ?? KindOfTheSubjectError(path.Parts, subject)
                ?? ResolvePath(path.Parts, ImmutableDictionary<string, Symbol>.Empty, null)), subject),
            CasePatternSyntax { Parts.Count: >= 2 } path => AtSubjectInstance(Spelled(path.Parts, path.HeadTypeArguments, path.Location,
                OwnerQualifiedVariant(path.Parts, subject)
                ?? SlotVariant(path.Parts, subject) ?? RejectionHolderInAPattern(path.Parts)
                ?? KindOfTheSubjectError(path.Parts, subject)
                ?? ResolvePath(path.Parts, ImmutableDictionary<string, Symbol>.Empty, null)), subject),
            _ => null,
        };

    private Symbol? ResolvePatternName(string typeName, BoundType? subject)
    {
        if (typeName.IndexOf('.') < 0)
            return typeName == "Some" ? new Symbol.BuiltIn("Some") : VariantOf(typeName, subject) ?? DeclarationNamed(typeName);
        var parts = typeName.Split('.');
        return AtSubjectInstance(OwnerQualifiedVariant(parts, subject)
            ?? SlotVariant(parts, subject) ?? RejectionHolderInAPattern(parts)
            ?? KindOfTheSubjectError(parts, subject)
            ?? ResolvePath(parts, ImmutableDictionary<string, Symbol>.Empty, null), subject);
    }

    /// <summary>The error a handling-form arm reads while its pattern is typed; null elsewhere.</summary>
    private BoundType? _handledErrors;

    private Symbol.Variant? KindOfTheSubjectError(IReadOnlyList<string> parts, BoundType? subject) =>
        _handledErrors is { } handled && subject is not null && ModuleAnalysis.SameType(subject, handled)
        && _analysis.KindOfALeftOutError(parts, subject, InjectionScope) is { } kind
            ? new Symbol.Variant(subject, kind)
            : null;

    private Symbol.Member? RejectionHolderInAPattern(IReadOnlyList<string> parts) =>
        parts.Count >= 3
        && string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
        && _analysis.ConstructType(string.Join(".", parts.Take(parts.Count - 2))) is { } owner
        && _analysis.DeclaresInlineRejection(owner, parts[^1])
            ? new Symbol.Member(null, parts[^1])
            : null;

    private Symbol? AtSubjectInstance(Symbol? symbol, BoundType? subject) =>
        symbol is Symbol.Variant { Owner.TypeArguments.Count: 0 } variant
        && subject is not null
        && _analysis.ResolveBaseType(subject)?.Base is { TypeArguments.Count: > 0 } instance
        && _analysis.GenericUnionOf(instance) is not null
        && instance.Identity == (_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner).Identity
            ? new Symbol.Variant(instance, variant.Name)
            : symbol;

    private Symbol.Variant? OwnerQualifiedVariant(IReadOnlyList<string> parts, BoundType? slot)
    {
        if (parts.Count < 3 || !string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
            || _analysis.NamesCaseAsWritten(parts))
            return null;
        IReadOnlyList<string> spelled = [.. parts.Take(parts.Count - 2), parts[^1]];
        return (SlotVariant(spelled, slot)
                ?? ResolvePath(spelled, ImmutableDictionary<string, Symbol>.Empty, null) as Symbol.Variant)
            is { } variant && _analysis.VariantDomainOf(variant.Owner, InjectionScope)?.IsEnum != true
            ? variant
            : null;
    }

    private Symbol.Variant? SlotVariant(IReadOnlyList<string> parts, BoundType? slot)
    {
        var here = parts.Count == 2 ? _analysis.BindTypeNamed(parts[0]) : null;
        if (parts.Count != 2 || slot is null
            || _analysis.ResolveBaseType(slot) is not { } resolved
            || !resolved.AliasPath.Append(resolved.Base).Any(step => string.Equals(step.Name.Head, parts[0], StringComparison.Ordinal)
                && (here is null || here.Identity == step.Identity))
            || _analysis.VariantDomainOf(slot, InjectionScope) is not { } domain
            || !domain.Declares(parts[1]))
            return null;
        return new Symbol.Variant(resolved.Base, parts[1]);
    }

    private Symbol.Variant? WrappedVariant(IReadOnlyList<string> parts, BoundType type, int depth)
    {
        if (depth > 8)
            return null;
        if (SlotVariant(parts, type) is { } variant)
            return variant;
        foreach (var argument in (_analysis.ResolveBaseType(type)?.Base ?? type).TypeArguments)
            if (WrappedVariant(parts, argument, depth + 1) is { } inner)
                return inner;
        return null;
    }

    private Symbol? ColorColorStatic(IReadOnlyList<string> parts, BoundSite? site)
    {
        if (parts.Count != 2 || site is not { } here
            || SiteIndex.ScopeTypeOf(here, parts[0]) is not { } headType)
            return null;
        switch (ColorColorCalls.StaticReading(parts[0], parts[1], headType, _analysis))
        {
            case ColorColorCalls.StaticMember.Variant when headType.Bind(_analysis) is { } owner:
                return WrappedVariant(parts, owner, 0) ?? new Symbol.Variant(_analysis.ResolveBaseType(owner)?.Base ?? owner, parts[1]);
            case ColorColorCalls.StaticMember.Value or ColorColorCalls.StaticMember.Constructor:
                return new Symbol.BuiltIn(parts[0] + "." + parts[1]);
            default:
                return null;
        }
    }

    private BoundType? BindingType(Symbol symbol) => symbol switch
    {
        Symbol.ArmBinder binder => _typed.TypeOf(binder.Binder),
        Symbol.Let let => _typed.TypeOf(let.Statement),
        Symbol.LambdaParam parameter => _typed.TryGetLambdaParameter(parameter.Lambda, parameter.Index, out var type) ? type : null,
        _ => null,
    };

    private (string? Message, int? Lacks)? CaseMemberRefusal(QualifiedNameExpressionSyntax path)
    {
        if (_typed.PathPrefixCaseOf(path.Location) is not { } binderCase)
            return InlineRejectionMemberRefusal(path);
        var read = _analysis.CaseMembersOf(path.Parts, binderCase.Parts - 1, binderCase.Case.Owner);
        if (read.Lacks is { } lacks)
            return (null, lacks);
        if (read.Untyped is { } untyped && untyped + 1 < path.Parts.Count)
            return ($"the type of `{string.Join(".", path.Parts.Take(untyped + 1))}` cannot be inferred here", null);
        if (path.HeadTypeArguments.Count == 0
            && binderCase is var prefix
            && _analysis.GenericUnionOf(prefix.Case.Owner) is { } generic
            && (_analysis.ResolveBaseType(prefix.Case.Owner)?.Base ?? prefix.Case.Owner).TypeArguments.Count != generic.Parameters.Count)
            return ($"cannot infer {string.Join(" and ", generic.Parameters.Select(parameter => $"`{parameter}`"))} of `{generic.Name}` "
                + $"for `{string.Join(".", path.Parts.Take(prefix.Parts))}`: nothing here pins it. "
                + $"Write `{generic.Name}<{string.Join(", ", generic.Parameters.Select(_ => "…"))}>.{prefix.Case.Name}`, "
                + "or use the value where a slot states its type", null);
        return null;
    }

    private (string? Message, int? Lacks)? InlineRejectionMemberRefusal(QualifiedNameExpressionSyntax path)
    {
        for (var index = 1; index + 1 < path.Parts.Count; index++)
        {
            if (_analysis.ConstructType(string.Join(".", path.Parts.Take(index))) is not { } owner
                || !_analysis.DeclaresInlineRejection(owner, path.Parts[index])
                || _analysis.NamesAnExample(path.Parts, index))
                continue;
            var read = _analysis.CaseMembersOf(path.Parts, index, owner, rejection: true);
            if (read.Lacks is { } lacks)
                return (null, lacks);
            if (read.Untyped is { } untyped && untyped + 1 < path.Parts.Count)
                return ($"the type of `{string.Join(".", path.Parts.Take(untyped + 1))}` cannot be inferred here", null);
            return null;
        }
        return null;
    }

    /// <summary>The function a call such as <c>Color.Red.Describe()</c> applies to the case its dotted name names
    /// before the last part, read as a member of that case's owner; <paramref name="read"/> otherwise.</summary>
    private Symbol? CaseReceiver(
        QualifiedNameExpressionSyntax path, Symbol? read, ImmutableDictionary<string, Symbol> env, BoundSite? site)
    {
        if (read is not Symbol.Member { Owner: null, ExampleOwner: null } member
            || path.Parts.Count < 3
            || ResolvePath([.. path.Parts.Take(path.Parts.Count - 1)], env, site) is not Symbol.Variant { Owner: var owner }
            || _analysis.ResolveBaseType(owner)?.Base is not { } taken
            || FunctionSymbol(path.Parts[^1]) is not { } declaration
            || NamesAHiddenFunction(declaration)
            || FunctionNamed(declaration.Module, declaration.Name) is not { Params: [{ Type: { } firstType }, ..] }
            || _analysis.BindTypeIn(firstType, declaration.Module) is not { } first
            || _analysis.ResolveBaseType(first)?.Base is not { } slot
            || !ModuleAnalysis.SameType(slot, taken))
            return read;
        return member with { Owner = owner };
    }

    private bool ReadsThroughAGuard(QualifiedNameExpressionSyntax path) =>
        _guardedPaths is not null
        && _guardedPaths.TryGetValue(path.Location, out var guarded)
        && guarded.PartCount == path.Parts.Count;

    /// <summary>The member <paramref name="read"/> a dotted value path reads, through the value an option prefix holds
    /// where a presence test proves that prefix holds one, as in <c>N == None || N.Length &gt; 0</c>.</summary>
    private Symbol? GuardedRead(
        QualifiedNameExpressionSyntax path, Symbol? read, ImmutableDictionary<string, Symbol> env, BoundSite? site)
    {
        if (read is not Symbol.Member { Owner: not null, ExampleOwner: null } member
            || _guardedPaths is null
            || !_guardedPaths.TryGetValue(path.Location, out var guarded)
            || guarded.PartCount != path.Parts.Count
            || !ValueHead(path.Parts, env, site))
            return read;
        var head = path.Parts[0];
        var owner = (site is { } at
                ? HirReader.SynthesizeIdentifier(head, NoLocation, at.Scope, at.Types, at.BoundTypes, _analysis)
                : null)
            ?? (env.TryGetValue(head, out var bound) ? BindingType(bound)
                : site is { } here && here.BoundTypes.TryGetValue(head, out var declared) ? declared
                : null);
        for (var i = 1; i < path.Parts.Count && owner is not null; i++)
        {
            if (guarded.Segments.Contains(i)
                && _analysis.ResolveBaseType(owner) is
                    { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } })
                owner = payload;
            if (i < path.Parts.Count - 1)
                owner = _analysis.MemberTypeOf(owner, path.Parts[i]);
        }
        if (owner is null)
            return read;
        _guardedPrefixes[path] = member.Owner;
        return member with { Owner = owner };
    }

    private Symbol? ResolvePath(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env, BoundSite? site)
    {
        if (parts.Count == 0) return null;
        var head = parts[0];
        if (parts.Count >= 3 && ColorColorStatic([parts[0], parts[1]], site) is Symbol.BuiltIn
            && Reader.SynthesizePath([parts[0], parts[1]], NoLocation, EmptyScope, EmptyTypes, null, _analysis) is { } staticValue)
        {
            var reached = staticValue;
            for (var i = 2; i < parts.Count - 1 && reached is not null; i++)
                reached = _analysis.MemberTypeOf(reached, parts[i]);
            reached ??= Reader.SynthesizePath(
                [.. parts.Take(parts.Count - 1)], NoLocation, EmptyScope, EmptyTypes, null, _analysis);
            return new Symbol.Member(reached, parts[^1]);
        }
        if (env.ContainsKey(head) || site is { } here && here.Binders.Contains(head))
        {
            var owner = site is { } at
                ? parts.Count == 2
                    ? HirReader.SynthesizeIdentifier(head, NoLocation, at.Scope, at.Types, at.BoundTypes, _analysis)
                    : Reader.SynthesizePath(
                        [.. parts.Take(parts.Count - 1)], NoLocation, at.Scope, at.Types, at.BoundTypes, _analysis, at.Binders)
                : null;
            var headType = env.TryGetValue(head, out var headSymbol) ? BindingType(headSymbol)
                : site is { } declaredAt && declaredAt.BoundTypes.TryGetValue(head, out var declaredHead) ? declaredHead
                : null;
            if (owner is null && headType is not null)
            {
                owner = headType;
                for (var i = 1; i < parts.Count - 1 && owner is not null; i++)
                    owner = _analysis.MemberTypeOf(owner, parts[i]);
            }
            return new Symbol.Member(owner, parts[^1]);
        }
        var prefix = string.Join(".", parts.Take(parts.Count - 1));
        var last = parts[^1];
        if (_analysis.ExampleRootReadings(parts, unselected: true) is [var example]
            && _analysis.ExampleRootType(example) is { } exampleType)
        {
            return example.Length == parts.Count
                ? new Symbol.Example(exampleType, last)
                : new Symbol.Member(_analysis.ExamplePathType([.. parts.Take(parts.Count - 1)], unselected: true), last)
                    { ExampleOwner = exampleType };
        }
        if (parts.Count >= 2 && _analysis.ExampleRootReadings(parts, unselected: true).Count == 0
            && _analysis.ConstructType(head) is null
            && _analysis.ReachedExampleType(head, parts[1]) is { } rooted)
        {
            if (parts.Count == 2) return new Symbol.Example(rooted, last);
            BoundType? read = rooted;
            for (var i = 2; i < parts.Count - 1 && read is not null; i++)
                read = _analysis.MemberTypeOf(read, parts[i]);
            return new Symbol.Member(read, last) { ExampleOwner = rooted };
        }
        if (ConstantRoot(parts) is { } constantRoot)
        {
            var read = constantRoot.Type;
            for (var i = constantRoot.Parts; i < parts.Count - 1 && read is not null; i++)
                read = ConstantHop(read, parts[i]);
            return new Symbol.Member(read, last);
        }
        if (QualifiedConstants.TryGetValue(string.Join(".", parts), out var qualifiedConstant))
            return qualifiedConstant is null ? null : new Symbol.Declaration(qualifiedConstant, last);
        if (QualifiedFunctions.TryGetValue(string.Join(".", parts), out var qualifiedFunction))
            return qualifiedFunction is null ? null : new Symbol.Declaration(qualifiedFunction, last);
        if ((_analysis.ConstructType(prefix) ?? _analysis.ImportQualifiedType(prefix)) is { } ownerType
            && _analysis.VariantDomainOf(ownerType, InjectionScope) is { } domain
            && domain.Declares(last)
            && _analysis.ResolveBaseType(ownerType)?.Base is { } ownerBase)
            return new Symbol.Variant(ownerBase, last);
        if (_analysis.CallReturnTypeRef(parts) is not null
            || _analysis.DeclaredCallParameters(parts) is not null)
            return new Symbol.Declaration(prefix, last);
        if (_analysis.ConstructType(string.Join(".", parts)) is { } qualifiedType)
            return TypeSymbol(qualifiedType, last);
        if (SymbolTable.IsBuiltInTypeName(head, includeErrorTypes: true))
            return new Symbol.BuiltIn(string.Join(".", parts));
        if (Capabilities.Resolve(string.Join(".", parts)) is { } capability)
            return new Symbol.Capability(capability);
        if (parts.Count >= 2 && _analysis.ConstructType(prefix) is { } segmentOwner)
            return _analysis.DeclaresInlineRejection(segmentOwner, last) ? new Symbol.Member(null, last) : null;
        // A function is no value, so a path reads no member off its name.
        if (parts.Count >= 2 && ResolvePath([.. parts.Take(parts.Count - 1)], env, site) is not (null or Symbol.Declaration))
            return new Symbol.Member(null, last);
        return null;
    }

    private Dictionary<string, List<(string Module, ConstDeclarationSyntax Constant)>>? _constants;

    private Dictionary<string, List<(string Module, ConstDeclarationSyntax Constant)>> Constants
    {
        get
        {
            if (_constants is not null) return _constants;
            _constants = new Dictionary<string, List<(string, ConstDeclarationSyntax)>>(StringComparer.Ordinal);
            foreach (var visible in _analysis.VisibleModules)
                foreach (var constant in DeclarationsOf(visible).OfType<ConstDeclarationSyntax>())
                {
                    if (constant.Name is not { } name) continue;
                    if (!_constants.TryGetValue(name, out var list))
                        _constants[name] = list = [];
                    list.Add((visible.Name, constant));
                }
            return _constants;
        }
    }

    /// <summary>The constant a bare name reads: this module's, else the one constant of that name an import brings.</summary>
    private Symbol.Declaration? ConstantSymbol(string name)
    {
        if (!Constants.TryGetValue(name, out var candidates)) return null;
        var own = candidates.FirstOrDefault(c => string.Equals(c.Module, _module.Name, StringComparison.Ordinal));
        if (own.Constant is not null) return new Symbol.Declaration(own.Module, name);
        var imports = ImportsOf(_module);
        var imported = candidates.Where(c => imports.Any(import =>
            string.Equals(import.ModulePath, c.Module, StringComparison.Ordinal)
            && ImportBindings.Brings(import, c.Constant))).ToList();
        return imported.Count == 1 ? new Symbol.Declaration(imported[0].Module, name) : null;
    }

    /// <summary>The type of one hop of a path off a constant, typed as <c>MemberSymbolType</c> types a hop off a
    /// value. A constant's members depend on its type alone, so the hop reads no scope.</summary>
    private BoundType? ConstantHop(BoundType owner, string member) =>
        _analysis.MemberTypeOf(owner, member)
        ?? _reader.SynthesizeMember(owner, member, NoLocation, NoSiteScope, EmptyTypes, null, _analysis, null)
        ?? HirReader.AliasValue(owner, member, _analysis);

    // A typed scope with no names: member typing opens type-gated members, such as those of `Bytes`, only for one.
    // Every use shares it, so its collections refuse a write.
    private static readonly TypedScope NoSiteScope = new(
        ImmutableDictionary<string, string>.Empty, ImmutableDictionary<string, WrittenType>.Empty,
        ImmutableDictionary<string, BoundType>.Empty, ImmutableHashSet<string>.Empty);

    /// <summary>The module constant that a proper prefix of <paramref name="parts"/> reads, the shortest first, and
    /// its declared type. A type name keeps its reading as a type.</summary>
    internal (int Parts, Symbol.Declaration Constant, BoundType? Type)? ConstantRoot(IReadOnlyList<string> parts)
    {
        for (var count = 1; count < parts.Count; count++)
        {
            var constant = count == 1
                ? _analysis.ConstructType(parts[0]) is null ? ConstantSymbol(parts[0]) : null
                : QualifiedConstants.TryGetValue(string.Join(".", parts.Take(count)), out var module) && module is not null
                    ? new Symbol.Declaration(module, parts[count - 1])
                    : null;
            if (constant is not null)
                return (count, constant, TypeOfConstant(constant));
        }
        return null;
    }

    internal ConstDeclarationSyntax? ConstantNamed(string module, string name) =>
        Constants.TryGetValue(name, out var candidates)
            ? candidates.FirstOrDefault(c => string.Equals(c.Module, module, StringComparison.Ordinal)).Constant
            : null;

    private Dictionary<string, string?>? _qualifiedConstants;

    /// <summary>Each qualified spelling of a constant (<c>Module.Name</c>, an import's alias or last segment) and the
    /// module that declares it; null where two modules answer one spelling.</summary>
    private Dictionary<string, string?> QualifiedConstants
    {
        get
        {
            if (_qualifiedConstants is not null) return _qualifiedConstants;
            var index = new Dictionary<string, string?>(StringComparer.Ordinal);
            void Offer(string key, string module)
            {
                if (index.TryGetValue(key, out var seen))
                {
                    if (!string.Equals(seen, module, StringComparison.Ordinal)) index[key] = null;
                    return;
                }
                index[key] = module;
            }
            foreach (var constant in DeclarationsOf(_module).OfType<ConstDeclarationSyntax>())
                if (constant.Name is { } name)
                    Offer(_module.Name + "." + name, _module.Name);
            foreach (var import in ImportsOf(_module))
            {
                if (import.ModulePath is not { } modulePath
                    || _analysis.ModuleNamed(modulePath) is not { } source
                    || ReferenceEquals(source, _module))
                    continue;
                foreach (var constant in DeclarationsOf(source).OfType<ConstDeclarationSyntax>())
                    if (constant.Name is { } name && ImportBindings.Brings(import, constant))
                        foreach (var qualifier in ImportBindings.QualifiersOf(import))
                            Offer(qualifier + "." + name, source.Name);
            }
            return _qualifiedConstants = index;
        }
    }

    private Dictionary<string, List<(string Module, FunctionDeclarationSyntax Function)>>? _functions;

    private Dictionary<string, List<(string Module, FunctionDeclarationSyntax Function)>> Functions
    {
        get
        {
            if (_functions is not null) return _functions;
            _functions = new Dictionary<string, List<(string, FunctionDeclarationSyntax)>>(StringComparer.Ordinal);
            foreach (var visible in _analysis.VisibleModules)
                foreach (var function in DeclarationsOf(visible).OfType<FunctionDeclarationSyntax>())
                {
                    if (function.Name is not { } fnName) continue;
                    if (!_functions.TryGetValue(fnName, out var list))
                        _functions[fnName] = list = [];
                    list.Add((visible.Name, function));
                }
            return _functions;
        }
    }

    private Symbol.Declaration? FunctionSymbol(string name)
    {
        if (!Functions.TryGetValue(name, out var candidates)) return null;
        var own = candidates.FirstOrDefault(c => string.Equals(c.Module, _module.Name, StringComparison.Ordinal));
        if (own.Function is not null) return new Symbol.Declaration(own.Module, name);
        var imports = ImportsOf(_module);
        var imported = candidates.Where(c => imports.Any(import =>
            string.Equals(import.ModulePath, c.Module, StringComparison.Ordinal)
            && ImportBindings.Brings(import, c.Function))).ToList();
        return imported.Count == 1 ? new Symbol.Declaration(imported[0].Module, name) : null;
    }

    /// <summary>The function a receiver call <c>x.F(y)</c> applies as <c>F(x, y)</c>: the one function of that name
    /// the module sees, taking the receiver and the written arguments. Null for a reserved intrinsic member.</summary>
    private Symbol.Declaration? ReceiverFunction(CallExpressionSyntax call, string member) =>
        !IntrinsicMemberCalls.IsReserved(member)
        && FunctionSymbol(member) is { } declaration && !NamesAHiddenFunction(declaration)
        && FunctionNamed(declaration.Module, declaration.Name) is { } function
        && function.Params.Count == call.Arguments.Count + 1
            ? declaration
            : null;

    private bool NamesAHiddenFunction(Symbol.Declaration declaration) =>
        !string.Equals(declaration.Module, _module.Name, StringComparison.Ordinal)
        && FunctionNamed(declaration.Module, declaration.Name) is { } function
        && !function.Visibility.IsImportable();

    private Dictionary<string, string?>? _qualifiedFunctions;

    private Dictionary<string, string>? _hiddenQualifiedFunctions;

    private Dictionary<string, string?> QualifiedFunctions
    {
        get
        {
            if (_qualifiedFunctions is not null) return _qualifiedFunctions;
            var index = new Dictionary<string, string?>(StringComparer.Ordinal);
            void Offer(string key, string module)
            {
                if (index.TryGetValue(key, out var seen))
                {
                    if (!string.Equals(seen, module, StringComparison.Ordinal)) index[key] = null;
                    return;
                }
                index[key] = module;
            }
            var hidden = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var function in DeclarationsOf(_module).OfType<FunctionDeclarationSyntax>())
                if (function.Name is { } fnName)
                    Offer(_module.Name + "." + fnName, _module.Name);
            foreach (var import in ImportsOf(_module))
            {
                if (import.ModulePath is not { } modulePath
                    || _analysis.ModuleNamed(modulePath) is not { } source
                    || ReferenceEquals(source, _module))
                    continue;
                var sourceDeclarations = DeclarationsOf(source);
                var types = new HashSet<string>(
                    sourceDeclarations.Select(VariantDomains.DeclaredTypeName).OfType<string>(), StringComparer.Ordinal);
                foreach (var function in sourceDeclarations.OfType<FunctionDeclarationSyntax>())
                {
                    if (function.Name is not { } fnName)
                        continue;
                    if (import.TypeList.Count > 0 && types.Contains(fnName))
                        continue;
                    foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    {
                        if (ImportBindings.Brings(import, function))
                            Offer(qualifier + "." + fnName, source.Name);
                        else if (ImportBindings.Hides(import, function) && !hidden.ContainsKey(qualifier + "." + fnName))
                            hidden[qualifier + "." + fnName] = source.Name;
                    }
                }
            }
            foreach (var key in index.Keys)
                hidden.Remove(key);
            _hiddenQualifiedFunctions = hidden;
            return _qualifiedFunctions = index;
        }
    }

    private Symbol.Declaration? HiddenQualifiedFunction(IReadOnlyList<string> parts)
    {
        _ = QualifiedFunctions;
        return _hiddenQualifiedFunctions!.TryGetValue(string.Join(".", parts), out var module)
            ? new Symbol.Declaration(module, parts[^1])
            : null;
    }

    internal FunctionDeclarationSyntax? FunctionNamed(string module, string name) =>
        Functions.TryGetValue(name, out var candidates)
            ? candidates.FirstOrDefault(c => string.Equals(c.Module, module, StringComparison.Ordinal)).Function
            : null;

    private Symbol? DeclarationNamed(string name)
    {
        if (_analysis.FunctionsByName.TryGetValue(name, out var function))
            return new Symbol.Declaration(
                _declaringModules.TryGetValue(function.Node, out var module) ? module : _module.Name, name);
        if (_analysis.BindTypeNamed(name) is { } type)
            return TypeSymbol(type, name);
        if (Capabilities.Resolve(name) is { } capability)
            return new Symbol.Capability(capability);
        if (SymbolTable.IsBuiltInTypeName(name, includeErrorTypes: true))
            return new Symbol.BuiltIn(name);
        return null;
    }

    private static Symbol TypeSymbol(BoundType type, string name) => type.Identity switch
    {
        BoundTypeIdentity.Declared declared => new Symbol.Declaration(declared.ModuleName, declared.Name),
        _ => new Symbol.BuiltIn(name),
    };

    private (Symbol.Variant? Variant, bool Fits)? SubjectMemberReading(string name, Symbol bound, BoundType? slot)
    {
        if (bound is not Symbol.Field || _subjectMembers is null || !_subjectMembers.TryGetValue(name, out var member)
            || slot is null || _analysis.VariantDomainOf(slot, InjectionScope) is not { } domain || !domain.Declares(name))
            return null;
        var variant = new Symbol.Variant(_analysis.ResolveBaseType(slot)?.Base ?? slot, name);
        var fits = member.Bind(_analysis) is { } memberType
            && _analysis.ResolveBaseType(memberType)?.Base is { } memberBase
            && ModuleAnalysis.SameType(memberBase, variant.Owner);
        return (variant, fits);
    }

    private bool SubjectMemberSpelledLikeAVariant(string name, ImmutableDictionary<string, Symbol> env) =>
        ReadsSubjectMember(name, env) && VisibleVariantOwners(name).Count > 0;

    private bool ReadsSubjectMember(string name, ImmutableDictionary<string, Symbol> env) =>
        _subjectMembers?.ContainsKey(name) == true
        && env.TryGetValue(name, out var bound) && bound is Symbol.Field;

    private Symbol? VariantOf(string name, BoundType? slot)
    {
        if (slot is not null
            && _analysis.VariantDomainOf(slot, InjectionScope) is { } domain
            && domain.Declares(name))
            return new Symbol.Variant(_analysis.ResolveBaseType(slot)?.Base ?? slot, name);
        Symbol? found = null;
        foreach (var candidate in VisibleVariantOwners(name))
        {
            if (found is not null) return null;
            found = new Symbol.Variant(candidate, name);
        }
        return found;
    }

    private bool IsTypeCase(Symbol.Variant variant) =>
        _analysis.VariantDomainOf(variant.Owner, InjectionScope)?.TypeCaseOf(variant.Name) is not null;

    private bool WritesItsInstance(SyntaxView? target) =>
        target is QualifiedNameExpressionSyntax { Parts: { Count: > 1 } parts } path
        && (path.HeadTypeArguments.Count > 0
            || _analysis.ConstructType(string.Join(".", parts.Take(parts.Count - 1)), path.Location) is { } owner
                && _analysis.ResolveBaseType(owner)?.Base.TypeArguments.Count > 0);

    private Symbol.Variant? SlotState(string name, BoundType slot) =>
        _analysis.VariantDomainOf(slot, InjectionScope) is { } domain && domain.Declares(name)
        && domain.TypeCaseOf(name) is null
            ? new Symbol.Variant(_analysis.ResolveBaseType(slot)?.Base ?? slot, name)
            : null;

    private Dictionary<string, List<BoundType>>? _variantOwners;

    private List<BoundType> VisibleVariantOwners(string variant)
    {
        if (_variantOwners is null)
        {
            _variantOwners = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            var seen = new HashSet<BoundTypeIdentity>();
            foreach (var visible in _analysis.VisibleModules)
                foreach (var declaration in DeclarationsOf(visible))
                {
                    var owner = declaration switch
                    {
                        UnionDeclarationSyntax union => union.Name,
                        EnumDeclarationSyntax e => e.Name,
                        ErrorDeclarationSyntax error => error.Name,
                        _ => null,
                    };
                    var foreignPrivate = !string.Equals(visible.Name, _module.Name, StringComparison.Ordinal)
                        && !VisibilityRules.IsImportable(declaration);
                    if (owner is null || _analysis.BindTypeNamed(owner) is not { } type
                        || foreignPrivate && type.Identity is BoundTypeIdentity.Declared { ModuleName: var boundModule }
                            && !string.Equals(boundModule, visible.Name, StringComparison.Ordinal)
                        || !seen.Add(type.Identity)
                        || _analysis.VariantDomainOf(type, InjectionScope) is not { } domain)
                        continue;
                    foreach (var name in domain.EffectiveVariants
                                 .Where(v => v.TypeCase is null).Select(v => v.Name)
                                 .Where(name => !foreignPrivate || _analysis.RejectionDomains.CaseCandidates(name).Domains
                                     .Any(candidate => candidate.DeclaringModule == visible.Name && candidate.Name == owner)))
                    {
                        if (!_variantOwners.TryGetValue(name, out var owners))
                            _variantOwners[name] = owners = [];
                        owners.Add(type);
                    }
                }
        }
        return _variantOwners.TryGetValue(variant, out var list) ? list : BuiltInVariantOwners(variant);
    }

    private List<BoundType> BuiltInVariantOwners(string variant) =>
        VariantDomains.BuiltInErrorDomains
            .Where(domain => domain.Declares(variant))
            .Select(domain => _analysis.BuiltInType(domain.Name, _syntax?.Location ?? NoLocation))
            .ToList();

    private sealed class SyntaxByReference : IEqualityComparer<SyntaxNode>
    {
        public static readonly SyntaxByReference Instance = new();

        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(SyntaxNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
