using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Hir;

/// <summary>The binder's typing pass: it walks each expression root of a module once and writes into the module's
/// <see cref="BoundFacts"/> each node's type, the conversion at the slot it fills, what each name resolves to, the joins
/// and the holes, and, as it finishes a root, the scope at each node. It reads the code through its own
/// <see cref="HirReader"/>, which carries what the pass has recorded so far.</summary>
internal sealed partial class HirTyping
{
    private readonly ModuleDecl _module;
    private readonly ModuleAnalysis _analysis;
    private BoundFacts _typed;
    private readonly Dictionary<AstNode, FunctionDecl> _bodies = new(ByReference.Instance);
    private readonly Dictionary<AstNode, string> _declaringModules = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundType?> _rootSlots = new(ByReference.Instance);

    private readonly HashSet<AstNode> _pathValues = new(ByReference.Instance);

    private readonly HashSet<AstNode> _unpinnedRowValues = new(ByReference.Instance);
    private readonly Dictionary<AstNode, FunctionDecl> _rowOwners = new(ByReference.Instance);
    private readonly Dictionary<AstNode, TransitionHead> _transitionHeads = new(ByReference.Instance);
    private readonly HashSet<AstNode> _opaqueRejections = new(ByReference.Instance);
    private readonly HashSet<AstNode> _ownedRejectionLeaves = new(ByReference.Instance);
    private readonly HashSet<AstNode> _functionCheckHeads = new(ByReference.Instance);
    private readonly HashSet<AstNode> _clauseFreeCheckLeaves = new(ByReference.Instance);
    private readonly HashSet<AstNode> _unclosedHeads = new(ByReference.Instance);

    private readonly Dictionary<AstNode, CallExpr> _targetCalls = new(ByReference.Instance);

    private HashSet<string>? _moduleQualifiers;

    private readonly HashSet<AstNode> _rejectionTargets = new(ByReference.Instance);

    private readonly HashSet<AstNode> _expectedRejections = new(ByReference.Instance);
    private readonly Dictionary<AstNode, TransitionsBlock> _transitionExpectedBlocks = new(ByReference.Instance);
    private readonly Dictionary<AstNode, HandlesGroup> _factExpectedGroups = new(ByReference.Instance);

    private readonly HashSet<AstNode> _variantTests = new(ByReference.Instance);

    private readonly Dictionary<AstNode, string> _conditions = new(ByReference.Instance);

    private readonly Dictionary<AstNode, Dictionary<string, BoundType?>> _rootNames = new(ByReference.Instance);

    private readonly Dictionary<AstNode, (FunctionDecl Function, ForallBlock Block)> _forallRoots = new(ByReference.Instance);
    private readonly Dictionary<AstNode, List<(AstNode Site, BoundType Type)>> _bindingUses = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundType> _bindingTypes = new(ByReference.Instance);
    private bool _bindingsPinned;

    private AstNode? _root;

    private (HashSet<AstNode> Named, HashSet<AstNode> Received, HashSet<AstNode> Nested) _reach = ([], [], []);

    private IReadOnlyDictionary<string, ScopeType>? _subjectMembers;

    private readonly Dictionary<AstNode, (string Name, BoundType Union, string Variant)> _eventBindings = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundType?> _returnSlots = new(ByReference.Instance);
    private VariantDomains.InjectionScope? _injectionScope;

    private sealed record TransitionHead(
        BoundType? Owner, string Entry, Dictionary<AstNode, BoundType?> Slots, IReadOnlyList<string> Entries)
    {
        public BoundType? Generic { get; init; }

        public VerifyExpectation? Expected { get; init; }
    }

    /// <summary>How this pass reads its module: the reader it starts with, or, while it walks a root, one that reads
    /// the types it has recorded and the types the root's <c>let</c>s hold so far.</summary>
    private HirReader _reader;

    internal HirReader Reader => _reader;

    private HirTyping(ModuleDecl module, ModuleAnalysis analysis)
    {
        _module = module;
        _analysis = analysis;
        _typed = new BoundFacts(module);
        _reader = HirReader.Typing(analysis);
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            if (function.Body is not null)
                _bodies[function.Body] = function;
        foreach (var visible in analysis.VisibleModules)
            foreach (var declaration in visible.Declarations)
                _declaringModules[declaration] = visible.Name;
        CollectRootSlots();
        CollectOpenForallBindings();
    }

    private void CollectOpenForallBindings()
    {
        foreach (var function in _module.Declarations.OfType<FunctionDecl>())
            foreach (var block in function.ForallBlocks)
            {
                if (!block.Bindings.Any(binding => OpenBinding(function, binding))) continue;
                if (block.Where is not null) _forallRoots[block.Where] = (function, block);
                foreach (var assertion in block.Assertions)
                {
                    foreach (var input in assertion.Inputs) _forallRoots[input] = (function, block);
                    var expected = assertion.Expected;
                    if (expected.EqualityValue is not null) _forallRoots[expected.EqualityValue] = (function, block);
                    if (expected.RejectsValue is not null) _forallRoots[expected.RejectsValue] = (function, block);
                    foreach (var emitted in expected.EmitsValues ?? []) _forallRoots[emitted] = (function, block);
                    foreach (var item in expected.PatternItems ?? [])
                    {
                        if (item.Field is not null) _forallRoots[item.Field] = (function, block);
                        if (item.Predicate is not null) _forallRoots[item.Predicate] = (function, block);
                    }
                }
            }
    }

    private bool UntypedBindingUse(AstNode node) =>
        node is IdentifierExpr id && _typed.SymbolOf(id) is Symbol.Parameter
        && _root is not null && _forallRoots.TryGetValue(_root, out var forall)
        && forall.Block.Bindings.Any(binding => string.Equals(binding.Name, id.Name, StringComparison.Ordinal)
            && OpenBinding(forall.Function, binding) && !_bindingTypes.ContainsKey(binding));

    internal static bool OpenBinding(FunctionDecl function, ForallBinding binding) =>
        binding.Type is null
        && !function.Params.Any(parameter => string.Equals(parameter.Name, binding.Name, StringComparison.Ordinal));

    private bool PinForallBindings()
    {
        _bindingsPinned = true;
        foreach (var pair in _bindingUses)
        {
            var binding = (ForallBinding)pair.Key;
            var uses = pair.Value;
            var distinct = new List<(AstNode Site, BoundType Type)>();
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
                if (_bindingTypes.TryGetValue(binding, out var type))
                {
                    if (!_rootNames.TryGetValue(pair.Key, out var names))
                        _rootNames[pair.Key] = names = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
                    names[binding.Name] = type;
                }
        return true;
    }

    private void CollectRootSlots()
    {
        foreach (var declaration in _module.Declarations)
        {
            switch (declaration)
            {
                case FunctionDecl function:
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
                    break;
                }
                case TypeAliasDecl alias:
                {
                    var baseType = _analysis.BindType(alias.BaseType);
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
                            Expectation(assertion.Expected, baseType, rejects,
                                expectedSource: $"expected value of type alias '{alias.Name}'", comparedByEquality: true);
                        }
                    break;
                }
                case ShapeDecl shape:
                    Aggregate(shape, shape.Name, shape.Fields, shape.Checks, shape.Examples, shape.Transitions);
                    break;
                case EntityDecl entity:
                    Aggregate(entity, entity.Name, entity.Fields, entity.Checks, entity.Examples, entity.Transitions);
                    break;
                case UnionDecl { Transitions: { } unionTransitions } union:
                    // A union's own block (#744): the state is the union value.
                    Aggregate(union, union.Name, [], [], [], unionTransitions, union.TypeParams);
                    break;
            }
        }
    }

    private void FunctionRows(
        IReadOnlyList<VerifyAssertion> assertions, FunctionDecl function, BoundType? result, BoundType? rejects)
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
            Expectation(assertion.Expected, result, rejects, function, comparedByEquality: true);
        }
    }

    private void Expectation(
        VerifyExpectation expected, BoundType? result, BoundType? rejects, FunctionDecl? owner = null, bool transitionRow = false,
        string? expectedSource = null, bool comparedByEquality = false, bool channelWhenTyped = false)
    {
        void Own(AstNode node)
        {
            if (owner is not null) _rowOwners[node] = owner;
        }
        if (expectedSource is not null)
            foreach (var item in expected.PatternItems ?? [])
                if (item.Field is { Path: [var name] } field)
                    Source(field.Value, $"field '{name}' of {expectedSource}");
        if (expected.EqualityValue is not null)
        {
            RowSlot(expected.EqualityValue, result);
            Source(expected.EqualityValue, expectedSource);
            _rowComparisons.Add(expected.EqualityValue);
            if (comparedByEquality && expected.ComparisonOp is "==" or "!=")
            {
                _equalityComparisons.Add(expected.EqualityValue);
                for (var operand = expected.EqualityValue; operand is SomeExpr some; operand = some.Value)
                    _rowComparisons.Add(some.Value);
            }
            Own(expected.EqualityValue);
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
        if (expected.PatternItems is null) return;
        foreach (var item in expected.PatternItems)
        {
            if (item.Field is not null)
            {
                _typed.RecordFieldOwner(item.Field, result);
                _variantTests.Add(item.Field.Value);
                Own(item.Field);
            }
            if (item.Predicate is not null)
            {
                Slot(item.Predicate, Boolean(item.Predicate));
                Own(item.Predicate);
            }
        }
    }

    private void Checks(IReadOnlyList<CheckClause> checks, BoundType? rejects, FunctionDecl? function = null,
        bool aliasMessages = false)
    {
        var channel = function is null ? null : ExternContracts.GetEffectiveRejects(function);
        var channelHasNoTypeSlot = channel is not null && rejects is null;
        foreach (var check in checks)
        {
            Condition(check.Condition, "a `check` condition");
            if (aliasMessages && RejectionForms.Resolve(check.RejectsExpr) is null)
            {
                Slot(check.RejectsExpr, _analysis.BuiltInType("String", check.RejectsExpr.Location));
                continue;
            }
            if (function is not null) _functionCheckHeads.Add(check.RejectsExpr);
            if (function is not null && RejectionHeads.RefusesParameterCheckHead(check.RejectsExpr, function))
            {
                if (channel is not null)
                    Rejection(check.RejectsExpr, null);
                continue;
            }
            if (function is not null && channel is null)
            {
                foreach (var leaf in ResultFlow.Leaves(check.RejectsExpr))
                {
                    _functionCheckHeads.Add(leaf);
                    _clauseFreeCheckLeaves.Add(leaf);
                    if (RejectionForms.Resolve(leaf) is null
                        || leaf is CallExpr call && (_analysis.CallCallee(call.Target) is not null
                            || _analysis.AliasCall(call.Target) is not null || IsReceiverCall(call, function)))
                        continue;
                    var unclosed = UnclosedCase(leaf);
                    if (unclosed is not null) _unclosedHeads.Add(leaf);
                    Rejection(leaf, unclosed);
                }
                continue;
            }
            if (function is not null && channel is not null && ResultFlow.Branches(check.RejectsExpr))
            {
                BranchingRejection(check.RejectsExpr, function);
                continue;
            }
            if (function is not null && check.RejectsExpr is CallExpr called
                && (_analysis.CallCallee(called.Target) is not null
                    || IsReceiverCall(called, function, channelHasNoTypeSlot)))
            {
                continue;
            }
            if (function is not null && BareMember(check.RejectsExpr) is { } member)
                Rejection(check.RejectsExpr, ChannelOf(function, check.RejectsExpr, member));
            else if (!channelHasNoTypeSlot || RejectionForms.ResolveNamed(check.RejectsExpr) is not null)
                Rejection(check.RejectsExpr, rejects);
        }
    }

    private bool IsReceiverCall(CallExpr call, FunctionDecl function, bool channelHasNoTypeSlot = false) =>
        call.Target is QualifiedIdentifierExpr { Parts.Count: >= 2 } path
            && function.Params.Any(parameter => parameter.Name == path.Parts[0])
            && (channelHasNoTypeSlot || _analysis.TakesAReceiver(path.Parts[^1]))
        || call.Target is MemberAccessExpr { Object: IdentifierExpr receiver } member
            && function.Params.Any(parameter => parameter.Name == receiver.Name)
            && (channelHasNoTypeSlot || _analysis.TakesAReceiver(member.MemberName));

    private void BranchingRejection(AstNode head, FunctionDecl function)
    {
        var site = new RejectionHeadSite(Channels: RejectionChannels.Of(function, _analysis.RejectionDomains));
        foreach (var leaf in ResultFlow.Leaves(head))
        {
            if ((leaf is not CallExpr call || _analysis.CallCallee(call.Target) is null)
                && RejectionHeads.OwnedRejectionAt(leaf, site, _analysis.RejectionScope) is not null)
            {
                Rejection(leaf, null);
                _ownedRejectionLeaves.Add(leaf);
            }
            else if (BareMember(leaf) is { } member && ChannelOf(function, leaf, member) is { } slot)
                Rejection(leaf, slot);
        }
    }

    private void Rejection(AstNode form, BoundType? channel)
    {
        Target(form);
        if (channel is not null) Slot(form, channel);
        else _opaqueRejections.Add(form);
    }

    private RejectionForm? BareMember(AstNode form) =>
        TypeChecker.BareVariantSpelling(form) is not null
        && RejectionForms.Resolve(form) is { Owner: null } member
        && !NamesAliasRejection(form)
            ? member
            : null;

    private BoundType? ChannelOf(FunctionDecl function, AstNode form, RejectionForm rejection)
    {
        if (form is CallExpr && _analysis.BareFunctionNames.Contains(rejection.Variant))
            return null;
        // The carrying channel's own type, bound where it is declared.
        var index = _analysis.RejectionDomains;
        return RejectionHeads.Judge(rejection, RejectionChannels.Of(function, index), _analysis.RejectionScope)
            is { Verdict: HeadVerdict.Resolved, Kind.Group: { IsAliasRejection: false } group }
            ? _analysis.BindTypeIn(TypeRef.Simple(group.Name), group.DeclaringModule)
            : null;
    }

    private BoundType? UnclosedCase(AstNode form) =>
        RejectionHeads.UnclosedHead(form, _analysis.BareFunctionNames) is { } unclosed
        && RejectionHeads.JudgeUnclosed(unclosed, _analysis.RejectionScope)
            is { Verdict: HeadVerdict.Resolved, Kind.Group: { IsAliasRejection: false } group }
            ? _analysis.BindTypeIn(TypeRef.Simple(group.Name), group.DeclaringModule)
            : null;

    private BoundType? RejectSlot(AstNode error)
    {
        if (_root is null
            || !_bodies.TryGetValue(_root, out var function)
            || ExternContracts.GetEffectiveRejects(function) is null
            || error is CallExpr called && _analysis.CallCallee(called.Target) is not null
            || BareMember(error) is not { } member)
            return null;
        if (ChannelOf(function, error, member) is { } slot)
            return slot;
        Rejection(error, null);
        return null;
    }

    private bool NamesAliasRejection(AstNode form) =>
        RejectionForms.Resolve(form) is { } written
        && RejectionHeads.NamesAliasRejection(written, _analysis.RejectionDomains);

    private void Target(AstNode form)
    {
        _rejectionTargets.Add(form);
        _typed.RecordRejectionHead(form.Location);
        switch (form)
        {
            case CallExpr call:
                _rejectionTargets.Add(call.Target);
                _typed.RecordRejectionHead(call.Target.Location);
                break;
            case ConstructExpr construct:
                _rejectionTargets.Add(construct.Type);
                break;
        }
    }

    private void Aggregate(
        AstNode declaration, string name, IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
        IReadOnlyList<ExampleBlock> examples, TransitionsBlock? transitions,
        IReadOnlyList<string>? typeParams = null)
    {
        var owner = _analysis.BindType(TypeRef.Simple(name));
        foreach (var field in fields)
            if (field.Default is not null)
                Slot(field.Default, _analysis.BindType(field.Type));
        Checks(checks, null);
        foreach (var example in examples)
        {
            var exampleType = example.Type is null ? owner : _analysis.BindType(example.Type) ?? owner;
            foreach (var assignment in example.Assignments)
                if (assignment.Path.Count > 0 && exampleType is not null)
                    BuildSlot(assignment.Value, exampleType, assignment.Path);
        }
        foreach (var check in checks)
            Self(check.Condition, owner);
        if (transitions is null) return;
        var decoration = _analysis.TransitionFold.Of(declaration);
        if (decoration is { Refused: true }) return;
        var state = transitions.TargetField is not { } targetField
            ? owner is not null && typeParams is { Count: > 0 } && owner.TypeArguments.Count == 0
                ? owner with
                {
                    TypeArguments = [.. typeParams.Select(parameter => BoundType.Made(
                        parameter, new BoundTypeIdentity.TypeParameter(_module.Name, name, parameter), [], new SourceLocation(0, 0)))],
                }
                : owner
            : owner is null ? null : _analysis.MemberTypeOf(owner, targetField);
        if (decoration is not null)
        {
            var seenDecorations = new HashSet<AstNode>(ByReference.Instance);
            foreach (var lent in decoration.Transitions)
            {
                if (lent.Decoration is not { Clauses: { } clauses } || !seenDecorations.Add(lent.Decoration))
                    continue;
                foreach (var check in clauses.Checks)
                {
                    Condition(check.Condition, "a `check` condition");
                    Self(check.Condition, owner);
                    Self(check.RejectsExpr, owner);
                    Target(check.RejectsExpr);
                }
                foreach (var update in clauses.WithUpdates)
                {
                    _typed.RecordFieldOwner(update, owner);
                    Self(update.Value, owner);
                    if (update.Path.Count > 0 && owner is not null)
                        FieldSlot(update.Value, owner, update.Path);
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
                    if (!arrow.Inherited && arrow.TargetVariant is { } target)
                    {
                        Slot(target, state);
                        TargetCall(target);
                        Self(target, owner);
                    }
                    foreach (var check in arrow.Checks)
                    {
                        Condition(check.Condition, "a `check` condition");
                        Self(check.Condition, owner);
                        Self(check.RejectsExpr, owner);
                        Target(check.RejectsExpr);
                    }
                    foreach (var update in arrow.WithUpdates)
                    {
                        _typed.RecordFieldOwner(update, owner);
                        Self(update.Value, owner);
                        if (update.Path.Count > 0 && owner is not null)
                            FieldSlot(update.Value, owner, update.Path);
                    }
                }
            }
        }
        if (transitions.InitRecord is { } record && owner is not null)
            foreach (var assignment in record)
                if (assignment.Path.Count > 0)
                    BuildSlot(assignment.Value, owner, assignment.Path);
        foreach (var group in transitions.Handles)
        {
            var events = _analysis.BindType(group.Union);
            foreach (var fact in group.Facts)
            {
                var held = events is null ? null : _analysis.CaseTypeOf(events, fact.Name, InjectionScope) is { } caseType
                    && caseType.Identity is not BoundTypeIdentity.Case
                        ? caseType
                        : null;
                var wholeName = RetiredFactBindings.BindingOf(fact, _analysis);
                void Root(AstNode root)
                {
                    Self(root, owner);
                    if (wholeName is { } binding && held is not null)
                        _rootNames[root][binding] = held;
                    else if (wholeName is { } wholeBinding && events is not null)
                    {
                        // The binding is the whole variant (D2 A).
                        _rootNames[root][wholeBinding] = events;
                        _eventBindings[root] = (wholeBinding, events, fact.Name);
                    }
                }
                ReservedHeadBinders(fact);
                foreach (var arrow in fact.Arrows)
                {
                    ArrowPatterns(fact, arrow, state, events);
                    BinderCollisions(fact, fact, arrow, []);
                    if (arrow.Guard is { } guard)
                    {
                        Condition(guard, "a `when` guard");
                        Root(guard);
                    }
                    if (arrow.TargetVariant is { } target)
                    {
                        Slot(target, state);
                        TargetCall(target);
                        Root(target);
                    }
                    foreach (var check in arrow.Checks)
                    {
                        Condition(check.Condition, "a `check` condition");
                        Root(check.Condition);
                        Root(check.RejectsExpr);
                        Target(check.RejectsExpr);
                    }
                    foreach (var update in arrow.WithUpdates)
                    {
                        _typed.RecordFieldOwner(update, owner);
                        Root(update.Value);
                        if (update.Path.Count > 0 && owner is not null)
                            FieldSlot(update.Value, owner, update.Path);
                    }
                }
            }
        }
        var rows = transitions.VerifyBlocks.SelectMany(block => block.Assertions)
            .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions));
        var claimRows = new HashSet<VerifyAssertion>(
            transitions.ForallBlocks.SelectMany(block => block.Assertions), ByReference.Instance);
        foreach (var assertion in rows)
        {
            if (assertion.TransitionHead() is { Target: IdentifierExpr target } head)
            {
                var generic = transitions.TargetField is null && state is { TypeArguments.Count: > 0 }
                    && state.TypeArguments.All(a => a.Identity is BoundTypeIdentity.TypeParameter)
                    ? state
                    : null;
                var bound = TransitionRowSlots(head, name, transitions, decoration);
                var rowSlots = claimRows.Contains(assertion)
                    ? bound.Select(entry => entry.Slot).Where(slot => slot.Declared is not null).ToList()
                    : Row(assertion, bound);
                foreach (var slot in rowSlots)
                    Source(slot.Input, slot.SourceIn($"transition '{target.Name}'"));
                var slots = new Dictionary<AstNode, BoundType?>(ByReference.Instance);
                foreach (var slot in rowSlots)
                    slots[slot.Input] = generic is null ? slot.Type
                        : slot.Kind == RowSlotKind.Receiver ? generic
                        : generic.TypeArguments.FirstOrDefault(a => a.Name.Head == slot.Declared!.Name && slot.Declared.TypeArgs.Count == 0)
                          ?? slot.Type;
                ImmutableArray<string> transitionNames = decoration is not null
                    ? [.. decoration.Transitions.Select(lent => lent.Declared.Name)]
                    : [.. transitions.Entries.Select(entry => entry.Name)];
                _transitionHeads[head] = new TransitionHead(
                    owner, target.Name, slots, transitionNames)
                {
                    Generic = generic,
                    Expected = assertion.Expected,
                };
            }
            else if (TransitionFacts.SequenceOf(assertion) is { } sequence)
            {
                var group = TransitionFacts.GroupOf(transitions, sequence, _analysis, TransitionFacts.UnionsIn(_analysis));
                var events = group is null ? null : _analysis.BindType(group.Union);
                if (group is not null)
                    Slot(sequence, _analysis.BindType(new TypeRef("List", [group.Union], sequence.Location)));
                foreach (var element in sequence.Elements)
                    Slot(element, events);
                if (TransitionFacts.FromStateOf(assertion) is { } from && !transitions.WholeRecord)
                {
                    Slot(from, state);
                    Source(from, TransitionFacts.FromStatePosition(name));
                }
                var rejects = group is not null && TransitionRejections.FactPayloads(group).Any();
                if (rejects && assertion.Expected.RejectsValue is { } rejected)
                    _factExpectedGroups[rejected] = group!;
                Expectation(assertion.Expected, state is not null && transitions.TargetField is null ? state : owner,
                    null, channelWhenTyped: rejects, expectedSource: TransitionFacts.ExpectedValuePosition(name));
                continue;
            }
            if (assertion.Expected.RejectsValue is { } form)
                _transitionExpectedBlocks[form] = transitions;
            Expectation(assertion.Expected, owner, null, transitionRow: true,
                expectedSource: TransitionFacts.ExpectedValuePosition(name));
        }
        foreach (var block in transitions.ForallBlocks)
            if (block.Where is not null) Slot(block.Where, Boolean(block.Where));
    }

    private void ArrowPatterns(TransitionEntry? fact, TransitionArrow arrow, BoundType? state, BoundType? events)
    {
        if (arrow.Inherited)
            return;
        var roots = ExpressionRootEnumerator.ArrowNodes(arrow).ToList();
        var patterns = new List<(AstNode Pattern, BoundType? Subject, bool Seeds)>();
        // A fact's head is typed once, with its first arrow.
        // A retired head `Case(x)` binds the whole value, as `Case x` does, and seeds no root.
        if (fact?.HeadPattern is { } head and not IdentifierExpr && ReferenceEquals(arrow, fact.Arrows[0]))
            patterns.Add((head, events, head is not BindingPattern && RetiredFactBindings.WholeBinderOf(head, _analysis) is null));
        else if (fact?.HeadPattern is { } bound && TransitionPatterns.Binds(bound))
            patterns.Add((bound, events, bound is not BindingPattern && RetiredFactBindings.WholeBinderOf(bound, _analysis) is null));
        if (arrow.SourcePatterns is { } sources)
            foreach (var source in sources)
                if (source is not IdentifierExpr)
                    patterns.Add((source, state, true));
        foreach (var (pattern, subject, seeds) in patterns)
            _transitionPatterns.Add(new TransitionPattern(pattern, subject, seeds ? roots : []));
        if (arrow.SourcePatterns is { Count: > 1 } list)
            _sourceLists.Add(list);
    }

    private void BinderCollisions(
        TransitionEntry entry, TransitionEntry? fact, TransitionArrow arrow, IReadOnlyList<string> capabilities)
    {
        if (arrow.Inherited || arrow.SourcePatterns is not { } sources)
            return;
        var reserved = Reserved(fact is not null, capabilities);
        foreach (var source in sources)
            ReservedBinders(source, "source", reserved);
        var bound = new List<(string Name, string By)>();
        foreach (var parameter in entry.Params)
            bound.Add((parameter.Name, $"the parameter `{parameter.Name}` of `{entry.Name}`"));
        if (fact?.HeadPattern is { } head && TransitionPatterns.Binds(head))
        {
            var retired = RetiredFactBindings.WholeBinderOf(head, _analysis);
            var spelled = retired is not null && head is CallExpr call
                ? $"{TrulicExpressionFormatter.Format(call.Target)} {retired.Name}"
                : TrulicExpressionFormatter.Format(head);
            if (RetiredFactBindings.BindingOf(fact, _analysis) is { } whole)
                bound.Add((whole, $"the head `{spelled}`"));
            else
                foreach (var binder in TransitionPatterns.Binders(head))
                    bound.Add((binder.Name, $"the head `{spelled}`"));
        }
        if (bound.Count == 0)
            return;
        foreach (var source in sources)
            foreach (var binder in TransitionPatterns.Binders(source))
                if (bound.FirstOrDefault(b => string.Equals(b.Name, binder.Name, StringComparison.Ordinal)) is { By: { } by })
                    _binderCollisions.Add((binder, new Diagnostic(
                        DiagnosticCodes.DuplicateDeclaration,
                        $"`{binder.Name}` is bound twice on this arrow: by {by} and by the source "
                            + $"`{TrulicExpressionFormatter.Format(source)}`; the guard, the target, the checks and the "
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

    private void ReservedHeadBinders(TransitionEntry fact)
    {
        if (fact.HeadPattern is { } head && TransitionPatterns.Binds(head))
            ReservedBinders(head, "head", Reserved(fact: true, []));
    }

    private void ReservedBinders(AstNode pattern, string role, List<(string Name, string What)> reserved)
    {
        foreach (var binder in TransitionPatterns.Binders(pattern))
            if (reserved.FirstOrDefault(r => string.Equals(r.Name, binder.Name, StringComparison.Ordinal)) is { What: { } what })
                _binderCollisions.Add((binder, new Diagnostic(
                    DiagnosticCodes.DuplicateDeclaration,
                    $"`{binder.Name}` names {what}, so the {role} `{TrulicExpressionFormatter.Format(pattern)}` cannot bind it",
                    DiagnosticSeverity.Error,
                    binder.Location)
                {
                    Help = $"rename the {role}'s binding",
                }));
    }

    private readonly List<(AstNode Binder, Diagnostic Diagnostic)> _binderCollisions = [];

    private sealed record TransitionPattern(AstNode Pattern, BoundType? Subject, IReadOnlyList<AstNode> Roots);

    private readonly List<TransitionPattern> _transitionPatterns = [];
    private readonly List<IReadOnlyList<AstNode>> _sourceLists = [];

    private void TypeTransitionPatterns()
    {
        if (_transitionPatterns.Count == 0)
            return;
        var walker = new Walker(this, new SiteIndex(null, _analysis), null, null, null, null,
            new Dictionary<LetStatement, BoundType>(ByReference.Instance));
        foreach (var (pattern, subject, roots) in _transitionPatterns)
        {
            walker.TransitionPattern(pattern, subject);
            foreach (var binder in TransitionPatterns.Binders(pattern))
                foreach (var root in roots)
                {
                    if (!_rootNames.TryGetValue(root, out var names))
                        _rootNames[root] = names = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
                    if (_seededBinders.Add((root, binder.Name)))
                        names[binder.Name] = _typed.TypeOf(binder);
                }
        }
        foreach (var (node, message, code, branchJoin) in walker.Causes())
            _typed.ReportHole(new Diagnostic(code, message, DiagnosticSeverity.Error, node.Location), node, [node],
                branchJoin: branchJoin ? node : null);
        foreach (var (node, cascade) in walker.Holes())
            _typed.RecordHole(node, new BoundFacts.Hole(cascade, [node]));
        foreach (var list in _sourceLists)
            SourceListBindings(list);
        foreach (var (binder, diagnostic) in _binderCollisions)
            _typed.ReportHole(diagnostic, binder, [binder]);
    }

    private readonly HashSet<(AstNode, string)> _seededBinders = new(RootNameComparer.Instance);

    private sealed class RootNameComparer : IEqualityComparer<(AstNode Root, string Name)>
    {
        public static readonly RootNameComparer Instance = new();
        public bool Equals((AstNode Root, string Name) x, (AstNode Root, string Name) y) =>
            ReferenceEquals(x.Root, y.Root) && string.Equals(x.Name, y.Name, StringComparison.Ordinal);
        public int GetHashCode((AstNode Root, string Name) obj) =>
            System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Root) ^ StringComparer.Ordinal.GetHashCode(obj.Name);
    }

    private void SourceListBindings(IReadOnlyList<AstNode> sources)
    {
        static string Spelled(AstNode pattern) => TrulicExpressionFormatter.Format(pattern);
        string Names(AstNode pattern) => TransitionPatterns.Binders(pattern) is { Count: > 0 } binders
            ? string.Join(", ", binders.Select(binder => $"`{binder.Name}`"))
            : "nothing";
        var first = sources[0];
        var firstBinders = TransitionPatterns.Binders(first);
        foreach (var other in sources.Skip(1))
        {
            var binders = TransitionPatterns.Binders(other);
            var sameNames = binders.Select(b => b.Name).OrderBy(n => n, StringComparer.Ordinal)
                .SequenceEqual(firstBinders.Select(b => b.Name).OrderBy(n => n, StringComparer.Ordinal), StringComparer.Ordinal);
            string? message = null;
            if (!sameNames)
                message = $"the sources of this arrow bind different names: `{Spelled(first)}` binds {Names(first)}, "
                    + $"`{Spelled(other)}` binds {Names(other)}; each pattern of a source list binds the same names, "
                    + "which the guard, the target and the checks read whichever state the arrow leaves";
            else
                foreach (var binder in binders)
                {
                    var mine = _typed.TypeOf(binder);
                    var theirs = _typed.TypeOf(firstBinders.First(b => b.Name == binder.Name));
                    if (mine is null || theirs is null || ModuleAnalysis.SameType(mine, theirs))
                        continue;
                    message = $"the sources of this arrow bind `{binder.Name}` at two types: `{binder.Name}` is "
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

    private void Self(AstNode root, BoundType? owner)
    {
        if (!_rootNames.TryGetValue(root, out var names))
            _rootNames[root] = names = new Dictionary<string, BoundType?>(StringComparer.Ordinal);
        names["self"] = owner;
    }

    private void Slot(AstNode node, BoundType? slot)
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

    private void FieldSlot(AstNode value, BoundType owner, IReadOnlyList<string> path)
    {
        Slot(value, PathSlot(owner, path));
        Source(value, FieldSource(owner, path));
    }

    private void BuildSlot(AstNode value, BoundType owner, IReadOnlyList<string> path)
    {
        if (path.Count > 1) _pathValues.Add(value);
        FieldSlot(value, owner, path);
    }

    private static string FieldSource(BoundType owner, IReadOnlyList<string> path) =>
        $"field '{string.Join(".", path)}' of '{owner.Name.Head}'";

    private void TargetCall(AstNode target)
    {
        if (target is CallExpr { Target: IdentifierExpr head } call)
            _targetCalls[head] = call;
    }

    private void RowSlot(AstNode node, BoundType? slot)
    {
        Slot(node, slot);
        _rowSlots.Add(node);
    }

    private readonly HashSet<AstNode> _rowSlots = new(ByReference.Instance);

    private readonly HashSet<AstNode> _undefinedSlots = new(ByReference.Instance);
    private readonly HashSet<AstNode> _rowComparisons = new(ByReference.Instance);
    private readonly HashSet<AstNode> _equalityComparisons = new(ByReference.Instance);

    private readonly Dictionary<AstNode, string> _slotSources = new(ByReference.Instance);

    private void Source(AstNode node, string? source)
    {
        if (source is not null && !_slotSources.ContainsKey(node)) _slotSources[node] = source;
    }

    private string? SourceOf(AstNode node)
    {
        if (_slotSources.TryGetValue(node, out var own))
            return own;
        foreach (var pair in _slotSources)
            if (Holds(pair.Key, node, 0))
                return pair.Value;
        return null;
    }

    private static bool Holds(AstNode holder, AstNode node, int depth, int limit = 16) =>
        depth < limit && HeldParts(holder).Any(part => ReferenceEquals(part, node) || Holds(part, node, depth + 1, limit));

    private static IEnumerable<AstNode> HeldParts(AstNode holder) => holder switch
    {
        SomeExpr some => [some.Value],
        ListExpr list => list.Elements,
        CallExpr repeat when ListBuilders.IsRepeat(repeat) => [repeat.Arguments[0]],
        CallExpr added when ListBuilders.AddedTo(added) is var (receiver, item) => [receiver, item],
        // A `map` callback's result is an element of the list it builds.
        CallExpr { Target: MemberAccessExpr { MemberName: var member }, Arguments: [LambdaExpr mapper] }
            when IntrinsicCallSignatures.CollectionOperation(member) is { ResultKind: CollectionResultKind.LambdaList } =>
            [mapper.Body],
        _ => ResultFlow.Leaves(holder).Where(leaf => !ReferenceEquals(leaf, holder)),
    };

    private static string CalleeSpelled(AstNode target, string noun) => target switch
    {
        IdentifierExpr id => $"{noun} '{id.Name}'",
        QualifiedIdentifierExpr path => $"{noun} '{string.Join(".", path.Parts)}'",
        _ => "the callee",
    };

    private ISet<AstNode> _present = new HashSet<AstNode>(ByReference.Instance);

    private Dictionary<SourceLocation, (int PartCount, List<int> Segments)>? _guardedPaths;

    private readonly Dictionary<AstNode, BoundType> _guardedPrefixes = new(ByReference.Instance);

    private readonly HashSet<AstNode> _keepsOption = new(ByReference.Instance);

    private readonly HashSet<AstNode> _wantsPayload = new(ByReference.Instance);

    private readonly Dictionary<AstNode, BoundType> _narrowedFrom = new(ByReference.Instance);

    private readonly HashSet<AstNode> _contextFreeMerges = new(ByReference.Instance);

    private readonly Dictionary<AstNode, BoundType?> _unpinnedTypes = new(ByReference.Instance);

    private LetStatement? _unannotated;

    private readonly HashSet<LetStatement> _readRefused = new(ByReference.Instance);

    private BoundType Boolean(AstNode at) => _analysis.BuiltInType("Boolean", at.Location);

    private void Condition(AstNode node, string clause)
    {
        Slot(node, Boolean(node));
        _conditions[node] = clause;
    }

    public static BoundFacts Type(ModuleDecl module, ModuleAnalysis analysis, LetStatement? unannotated = null)
    {
        var typer = new HirTyping(module, analysis)
        {
            _unannotated = unannotated,
            _present = OptionPresence.PresentReads(module, analysis.BuiltOver, analysis.TransitionFold),
            _guardedPaths = GuardedPaths.FindCandidates(
                module, analysis.BuiltOver.Count > 0 ? analysis.BuiltOver : [module], analysis.TransitionFold),
        };
        typer.TypeTransitionPatterns();
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver, analysis.TransitionFold).ToList();
        foreach (var root in roots)
            typer.TypeRoot(root);
        if (typer.PinForallBindings())
            foreach (var root in roots.Where(root => typer._forallRoots.ContainsKey(root.Node)))
            {
                typer._typed.RetractHoles(root.Node);
                typer.TypeRoot(root);
            }
        typer.TypeForallBindings();
        return typer._typed;
    }

    private VariantDomains.InjectionScope InjectionScope =>
        _injectionScope ??= _analysis.VariantInjectionScope();

    private void TypeRoot(ExpressionRoot root)
    {
        if (root.SecondaryOverload)
        {
            var saved = _typed;
            var scratch = new BoundFacts(_module);
            _typed = scratch;
            try
            {
                TypeRootCore(root);
            }
            finally
            {
                _typed = saved;
                saved.AddSecondaryOverload(scratch);
            }
            return;
        }
        TypeRootCore(root);
    }

    private void TypeRootCore(ExpressionRoot root)
    {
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
            ? _analysis.BindType(function.ReturnType)
            : _returnSlots.TryGetValue(root.Node, out var handlerResult) ? handlerResult : null;
        var rowOwner = _rowOwners.TryGetValue(root.Node, out var owner) ? owner : null;
        var names = _rootNames.TryGetValue(root.Node, out var declared) ? declared : null;
        if (names is not null)
            foreach (var name in names.Keys)
                if (!env.ContainsKey(name))
                    env = env.SetItem(name, new Symbol.Parameter(name));
        _root = root.Node;
        _reach = Walker.Reach(root.Node);
        _subjectMembers = root.PredicateSubject is null ? null : subjectFields;
        var pins = new Dictionary<LetStatement, BoundType>(ByReference.Instance);
        var written = new HashSet<LetStatement>(ByReference.Instance);
        var settled = new HashSet<LetStatement>(ByReference.Instance);
        _unpinnedTypes.Clear();
        _readRefused.Clear();
        _readsKnown = false;
        var lets = LetsWithin(root.Node);
        Walker walker;
        Dictionary<AstNode, List<AstNode>> refusedUnpinned = new(ByReference.Instance);
        Dictionary<AstNode, List<AstNode>> uninferredUnpinned = new(ByReference.Instance);
        var cycle = 0;
        for (var round = 0; ; round++)
        {
            walker = new Walker(this, sites, returnSlot, rowOwner, names,
                _eventBindings.TryGetValue(root.Node, out var eventBinding) ? eventBinding : null, pins);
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
        List<AstNode> Causes(AstNode node) =>
            walker.IsItsOwnCause(node) ? [node]
            : walker.RefusesAsAnotherDeclaration(node) ? [OutermostHolder(node, parents)]
            : CausesOf(node, root.Node, parents);
        foreach (var (node, message, code, branchJoin) in walker.Causes())
            _typed.ReportHole(new Diagnostic(code, message, DiagnosticSeverity.Error, node.Location), root.Node,
                Causes(node), walker.IsSlotRefusal(node), branchJoin ? node : null);
        foreach (var (node, cascade) in walker.Holes())
            _typed.RecordHole(node, new BoundFacts.Hole(cascade, Causes(node)));
        if (!_bindingsPinned && _forallRoots.TryGetValue(root.Node, out var forall))
        {
            var open = forall.Block.Bindings.Where(binding => OpenBinding(forall.Function, binding)).ToList();
            var openNames = new HashSet<string>(open.Select(binding => binding.Name), StringComparer.Ordinal);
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

    private void ForgetRoundsWithin(AstNode node)
    {
        var pending = new Stack<AstNode>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            _typed.ForgetRound(current);
            foreach (var child in AstWalk.Children(current))
                pending.Push(child);
        }
    }

    private static Dictionary<AstNode, AstNode> ParentsWithin(AstNode root)
    {
        var parents = new Dictionary<AstNode, AstNode>(ByReference.Instance);
        var pending = new Stack<AstNode>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            foreach (var child in AstWalk.Children(node))
            {
                if (parents.ContainsKey(child)) continue;
                parents[child] = node;
                pending.Push(child);
            }
        }
        return parents;
    }

    private static AstNode OutermostHolder(AstNode node, Dictionary<AstNode, AstNode> parents)
    {
        var outermost = node;
        for (var at = node; parents.TryGetValue(at, out var parent); at = parent)
            if (Holds(parent, node, 0))
                outermost = parent;
        return outermost;
    }

    private List<AstNode> CausesOf(AstNode node, AstNode root, Dictionary<AstNode, AstNode> parents)
    {
        AstNode? statement = null;
        for (var at = node; statement is null; )
        {
            if (at is LetStatement or ReturnStatement or RejectStatement or EmitStatement or IfStatement or ExprStatement)
                statement = at;
            else if (parents.TryGetValue(at, out var parent))
                at = parent;
            else
                break;
        }
        // A node the walk reached in a rebuilt tree is judged by its root.
        var causes = new List<AstNode> { statement ?? root };
        var pending = new Stack<AstNode>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            switch (_typed.SymbolOf(current))
            {
                case Symbol.Let let:
                    causes.Add(let.Statement);
                    break;
                case Symbol.ArmBinder binder:
                    causes.Add(binder.Binder);
                    break;
                case Symbol.ForallBinder binding:
                    causes.Add(binding.Binding);
                    break;
            }
            foreach (var child in AstWalk.Children(current))
                pending.Push(child);
        }
        return causes;
    }

    private static int LetsWithin(AstNode node)
    {
        var count = 0;
        var pending = new Stack<AstNode>();
        pending.Push(node);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is LetStatement) count++;
            foreach (var child in AstWalk.Children(current))
                pending.Push(child);
        }
        return count;
    }

    private static Diagnostic TypeNotInferred(AstNode node, string message) =>
        new Diagnostic(DiagnosticCodes.TypeNotInferred, message, DiagnosticSeverity.Error, node.Location);

    private void TypeForallBindings()
    {
        foreach (var function in _module.Declarations.OfType<FunctionDecl>())
            foreach (var block in function.ForallBlocks)
                foreach (var binding in block.Bindings)
                    TypeForallBinding(binding, ForallBindingTypes.BeforeTyping(binding, function));
        foreach (var (_, _, transitions, host) in TransitionClaims.Blocks(_module))
            foreach (var block in transitions.ForallBlocks)
            {
                var entry = TransitionClaims.EntryOf(block, transitions);
                foreach (var binding in block.Bindings)
                    TypeForallBinding(binding, TransitionClaims.BindingType(binding, entry, host));
            }
    }

    private void TypeForallBinding(ForallBinding binding, TypeRef? declared)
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
        private readonly ExpressionRoot? _root;
        private readonly ModuleAnalysis _analysis;
        private readonly Dictionary<(SourceLocation, string), ScopeType?> _lets = new();
        private readonly Places _syntactic;
        private readonly Places _live;
        private readonly Dictionary<AstNode, AstNode> _parents = new(ByReference.Instance);

        private readonly HashSet<(Type, SourceLocation, SourceLocation?)> _stale = [];
        private readonly Dictionary<AstNode, HashSet<(Type, SourceLocation, SourceLocation?)>> _pending = new(ByReference.Instance);
        private HashSet<(Type, SourceLocation, SourceLocation?)> _marking = [];

        private bool _all;

        public SiteIndex(ExpressionRoot? root, ModuleAnalysis analysis)
        {
            _root = root;
            _analysis = analysis;
            var sites = root is null ? [] : HirReader.Typing(analysis).Collect(root.Value, analysis, static _ => true);
            _syntactic = new Places(sites);
            _live = new Places(sites);
            if (root is null) return;
            Parent(root.Value.Node);
            _all = !root.Value.Scope.ContainsKey("self") && FreeIdentifiers.ReferencesName(root.Value.Node, "self");
        }

        private void Parent(AstNode node)
        {
            foreach (var child in AstWalk.Children(node))
            {
                _parents[child] = node;
                Parent(child);
            }
        }

        public Dictionary<(SourceLocation, string), ScopeType?> Lets => _lets;

        public BoundSite? Find(AstNode node)
        {
            if (_stale.Count > 0 && (_all || _stale.Contains(Place(node)))) Refresh(node);
            return _live.Find(node);
        }

        public BoundSite? FindSyntactic(AstNode node) => _syntactic.Find(node);

        /// <summary>The site of each node of the root, with every <c>let</c> at its type: the sites a retyped
        /// <c>let</c> left stale and nothing looked up again are brought up to date, and a <c>let</c> the walk never
        /// retyped takes the type its value was given, read from <paramref name="known"/>. A root with a <c>match</c>
        /// that <paramref name="handlings"/> settles as handling a rejection is read again, so its arms bind as the
        /// handling says.</summary>
        public IEnumerable<BoundSite> Settled(Func<AstNode, BoundType?> known, Func<MatchExpr, RejectionHandling?> handlings)
        {
            _handlings = handlings;
            if (_root is { } root)
            {
                SettleLets(root.Node, Reader(known));
                if (HandlesARejection(root.Node, handlings))
                {
                    _all = true;
                    _stale.Add(Place(root.Node));
                }
            }
            if (_stale.Count > 0) Refresh(looked: null, known);
            return _live.Sites;
        }

        private Func<MatchExpr, RejectionHandling?>? _handlings;

        private HirReader Reader(Func<AstNode, BoundType?>? known) =>
            HirReader.Typing(_analysis).With(known, _lets).WithHandlings(_handlings);

        private static bool HandlesARejection(AstNode node, Func<MatchExpr, RejectionHandling?> handlings) =>
            node is MatchExpr match && handlings(match) is not null
            || AstWalk.Children(node).Any(child => HandlesARejection(child, handlings));

        private void SettleLets(AstNode node, HirReader reader)
        {
            if (node is Block block)
            {
                var statements = block.Statements.ToList();
                if (block.TrailingExpr is { } trailing) statements.Add(trailing);
                for (var i = 0; i + 1 < statements.Count; i++)
                {
                    if (statements[i] is not LetStatement let || _lets.ContainsKey((let.Location, let.Name))
                        || _live.Find(let.Value) is not { } own || _live.Find(statements[i + 1]) is not { } next)
                        continue;
                    var inferred = reader.InferLetScopeType(let, own.Scope, own.Types, own.BoundTypes, _analysis);
                    if (SameScopeType(inferred, ScopeTypeOf(next, let.Name)))
                        continue;
                    // Every node after the `let` has it in scope, not only those that read it: the root is walked
                    // again with the type.
                    _lets[(let.Location, let.Name)] = inferred;
                    _all = true;
                    _stale.Add(Place(_root!.Value.Node));
                }
            }
            foreach (var child in AstWalk.Children(node))
                SettleLets(child, reader);
        }

        public void Retype(LetStatement let, ScopeType? type)
        {
            _lets[(let.Location, let.Name)] = type;
            if (_root is null) return;
            if (_all || !_parents.TryGetValue(let, out var parent) || parent is not Block block)
            {
                _all = true;
                _stale.Add(Place(_root.Value.Node));
                return;
            }
            var (mentions, positions) = Mentions(block);
            var names = new HashSet<string>(StringComparer.Ordinal) { let.Name };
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
                Mark(i < block.Statements.Count ? block.Statements[i] : block.TrailingExpr!, names);
                if (names.Count > known) Readers(i);
            }
        }

        private readonly Dictionary<Block, (Dictionary<string, List<int>>, Dictionary<AstNode, int>)> _mentions = new(ByReference.Instance);

        private (Dictionary<string, List<int>> Mentions, Dictionary<AstNode, int> Positions) Mentions(Block block)
        {
            if (_mentions.TryGetValue(block, out var known)) return known;
            var mentions = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var positions = new Dictionary<AstNode, int>(ByReference.Instance);
            void Mention(AstNode node, int at)
            {
                var name = node switch
                {
                    IdentifierExpr identifier => identifier.Name,
                    QualifiedIdentifierExpr { Parts.Count: > 0 } path => path.Parts[0],
                    _ => null,
                };
                if (name is null) { }
                else if (!mentions.TryGetValue(name, out var list)) mentions[name] = [at];
                else if (list[^1] != at) list.Add(at);
                foreach (var child in AstWalk.Children(node)) Mention(child, at);
            }
            var statements = block.Statements.ToList();
            if (block.TrailingExpr is { } trailing) statements.Add(trailing);
            for (var at = 0; at < statements.Count; at++)
            {
                positions[statements[at]] = at;
                Mention(statements[at], at);
            }
            return _mentions[block] = (mentions, positions);
        }

        private void Mark(AstNode statement, HashSet<string> names)
        {
            _marking = [];
            if (!Stale(statement, names)) return;
            if (_pending.TryGetValue(statement, out var places)) places.UnionWith(_marking);
            else _pending[statement] = _marking;
            _stale.UnionWith(_marking);
        }

        private bool Stale(AstNode node, HashSet<string> names)
        {
            var reads = node switch
            {
                IdentifierExpr identifier => names.Contains(identifier.Name),
                QualifiedIdentifierExpr { Parts.Count: > 0 } path => names.Contains(path.Parts[0]),
                _ => false,
            };
            List<AstNode>? unread = null;
            foreach (var child in AstWalk.Children(node))
                if (Stale(child, names)) reads = true;
                else (unread ??= []).Add(child);
            if (!reads) return false;
            if (node is LetStatement read) names.Add(read.Name);
            if (Binds(node))
            {
                StaleAll(node);
                return true;
            }
            _marking.Add(Place(node));
            // A callback beside the value that reads the name takes its parameter from it.
            foreach (var child in unread ?? [])
                StaleBinders(child);
            return true;
        }

        private static bool Binds(AstNode node) => node is LambdaExpr or MatchExpr or TableExpr;

        private void StaleBinders(AstNode node)
        {
            if (Binds(node)) StaleAll(node);
            else
                foreach (var child in AstWalk.Children(node))
                    StaleBinders(child);
        }

        private void StaleAll(AstNode node)
        {
            _marking.Add(Place(node));
            foreach (var child in AstWalk.Children(node))
                StaleAll(child);
        }

        private void Refresh(AstNode? looked, Func<AstNode, BoundType?>? known = null)
        {
            var reader = Reader(known);
            if (_all)
            {
                _stale.Clear();
                Take(reader.Collect(_root!.Value, _analysis, static _ => true));
                return;
            }
            AstNode? outer = null;
            for (AstNode? at = looked; at is not null; at = _parents.TryGetValue(at, out var up) ? up : null)
                if (_pending.ContainsKey(at)) outer = at;
            var statements = _pending.Keys.Where(held => outer is null || ReferenceEquals(held, outer) || Within(held, outer)).ToList();
            var stale = new HashSet<(Type, SourceLocation, SourceLocation?)>();
            foreach (var held in statements)
            {
                stale.UnionWith(_pending[held]);
                _stale.ExceptWith(_pending[held]);
                _pending.Remove(held);
            }
            foreach (var statement in statements)
            {
                if (statements.Any(other => Within(statement, other))) continue;
                var node = statement is LetStatement held ? held.Value : statement;
                if (_live.Find(node) is not { } seed) continue;
                // The block's `let`s before the statement that it reads, at the types they hold.
                var reads = new HashSet<string>(StringComparer.Ordinal);
                FreeIdentifiers.CollectHeads(statement, reads);
                var scope = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in seed.Scope) scope[pair.Key] = pair.Value;
                var types = new ScopeTypes(seed.Types, seed.BoundTypes);
                var retyped = new Dictionary<string, ScopeType?>(StringComparer.Ordinal);
                foreach (var before in ((Block)_parents[statement]).Statements.TakeWhile(s => !ReferenceEquals(s, statement)))
                    if (before is LetStatement let && reads.Contains(let.Name))
                    {
                        if (_lets.TryGetValue((let.Location, let.Name), out var type)) retyped[let.Name] = type;
                        else retyped.Remove(let.Name);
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

        public ScopeType? Reinferred(LetStatement let)
        {
            if (Find(let.Value) is not { } own) return null;
            return HirReader.Typing(_analysis).With(known: null, _lets)
                .InferLetScopeType(let, own.Scope, own.Types, own.BoundTypes, _analysis);
        }

        private void Take(IReadOnlyList<BoundSite> sites)
        {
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

        private bool Within(AstNode node, AstNode holder)
        {
            for (var at = node; _parents.TryGetValue(at, out var parent); at = parent)
                if (ReferenceEquals(parent, holder)) return true;
            return false;
        }

        private static (Type, SourceLocation, SourceLocation?) Place(AstNode node) => (node.GetType(), node.Location, node.End);

        private sealed class Places
        {
            private readonly Dictionary<AstNode, BoundSite> _byNode = new(ByReference.Instance);
            private readonly Dictionary<(Type, SourceLocation, SourceLocation?), BoundSite> _byPlace = new();

            public Places(IReadOnlyList<BoundSite> sites) => Replace(sites);

            public IEnumerable<BoundSite> Sites => _byNode.Values;

            public void Replace(IReadOnlyList<BoundSite> sites)
            {
                var nodes = new HashSet<AstNode>(ByReference.Instance);
                var places = new HashSet<(Type, SourceLocation, SourceLocation?)>();
                foreach (var site in sites)
                {
                    if (nodes.Add(site.Node)) _byNode[site.Node] = site;
                    if (places.Add(Place(site.Node))) _byPlace[Place(site.Node)] = site;
                }
            }

            public BoundSite? Find(AstNode node) =>
                _byNode.TryGetValue(node, out var site)
                    ? site
                    : _byPlace.TryGetValue(Place(node), out site) ? site : null;
        }
    }

    private sealed class Walker(
        HirTyping typer, SiteIndex sites, BoundType? returnSlot, FunctionDecl? rowOwner,
        Dictionary<string, BoundType?>? rootNames,
        (string Name, BoundType Union, string Variant)? eventBinding,
        IReadOnlyDictionary<LetStatement, BoundType> pins)
    {
        private readonly Dictionary<AstNode, BoundType> _expectedAt = new(ByReference.Instance);

        private readonly HashSet<AstNode> _functionArguments = new(ByReference.Instance);

        private readonly List<LetStatement> _unfinishedLets = [];

        private readonly List<LetStatement> _readMerges = [];

        private readonly HashSet<AstNode> _inherited = new(ByReference.Instance);

        private readonly HashSet<AstNode> _givenByPeers = new(ByReference.Instance);

        public Dictionary<AstNode, List<AstNode>> RefusedConstructions { get; } = new(ByReference.Instance);

        public Dictionary<AstNode, List<AstNode>> UninferredConstructions { get; } = new(ByReference.Instance);

        private int _pinnedValues;

        private readonly Dictionary<AstNode, BoundType?> _peerSlot = new(ByReference.Instance);

        private void Inherit(AstNode node)
        {
            if (!_inherited.Add(node)) return;
            IEnumerable<AstNode> parts = node switch
            {
                IfExpr or MatchExpr or TableExpr or Block or ExprStatement => ResultFlow.Leaves(node).Where(leaf => !ReferenceEquals(leaf, node)),
                ListExpr list => list.Elements,
                ConstructExpr map when OpenMap(map) => map.Assignments.SelectMany(entry => new[] { entry.Key!, entry.Value }),
                ConstructExpr open when OpenGeneric(open) is not null =>
                    ParameterisedFields(open.Assignments, _analysis.ConstructFields(open.Type)),
                ConstructExpr brace when GenericBraceVariant(brace, null) is { } variant =>
                    ParameterisedFields(brace.Assignments, GenericPayloadOf(variant)),
                SomeExpr some => [some.Value],
                CallExpr call when GenericVariant(call) is { } positional =>
                    call.Arguments.Where((argument, i) => GenericPayloadOf(positional) is { } payload && i < payload.Count
                        && _analysis.BindType(payload[i].Type) is { } declared && MentionsTypeParameter(declared)),
                CallExpr { Target: MemberAccessExpr { Object: var receiver } } builder
                    when CalledMember(builder.Target) is "add" or "set" && OpenBuilder(receiver) =>
                    builder.Arguments.Prepend(receiver),
                CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments: [var repeated, _] } => [repeated],
                CallExpr { Arguments: [var seed, LambdaExpr { Body: LambdaExpr step }] } fold
                    when CalledMember(fold.Target) == "fold" => [seed, step.Body],
                CallExpr { Arguments: [LambdaExpr callback] } mapped when CalledMember(mapped.Target) == "map" => [callback.Body],
                _ => [],
            };
            foreach (var part in parts) Inherit(part);
        }

        private IEnumerable<AstNode> ParameterisedFields(IEnumerable<FieldAssignment> assignments, IReadOnlyList<FieldDecl>? fields) =>
            assignments.Where(assignment => assignment.Path.Count == 1
                && fields?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared))
                .Select(assignment => assignment.Value);

        private IReadOnlyList<FieldDecl>? GenericPayloadOf(Symbol.Variant variant) =>
            _analysis.VariantDomainOf(_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner, typer.InjectionScope)
                ?.PayloadOf(variant.Name);

        private bool DeclaredReceiver(AstNode receiver, ImmutableDictionary<string, Symbol> env) => receiver switch
        {
            IdentifierExpr id => DeclaredName(_typed.SymbolOf(id) ?? env.GetValueOrDefault(id.Name), id, env),
            QualifiedIdentifierExpr path => DeclaredPath(path.Parts, path, env),
            MemberAccessExpr field => !ParameterisedMember(_typed.TypeOf(field.Object), field.MemberName)
                || DeclaredReceiver(field.Object, env),
            CallExpr call when CallsAFunction(call) => true,
            CallExpr call when TakesFromReceiver(call) && ReceiverOf(call.Target) is { } inner => DeclaredReceiver(inner, env),
            _ => false,
        };

        private bool CallsAFunction(CallExpr call) =>
            CalledFunction(call) is not null
            || call.Target is MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: > 1 }
               && CalledMember(call.Target) is { } name
               && IntrinsicCallSignatures.CollectionOperation(name) is null
               && _typed.SymbolOf(call.Target) is not Symbol.Variant and not Symbol.BuiltIn
               && typer.FunctionSymbol(name) is not null;

        private bool TakesFromReceiver(CallExpr call) =>
            CalledFunction(call) is null && IntrinsicMember(call.Target) is { Name: var name, Receiver: not null }
            && _typed.SymbolOf(call.Target) is not Symbol.BuiltIn
            && IntrinsicCallSignatures.CollectionOperation(name)?.ResultKind is null
                or CollectionResultKind.Receiver or CollectionResultKind.Walk or CollectionResultKind.ReduceElement
                or CollectionResultKind.ElementOption or CollectionResultKind.MapKeys or CollectionResultKind.MapValues;

        private readonly Dictionary<AstNode, AstNode> _binderSubjects = new(ByReference.Instance);

        private bool DeclaredName(Symbol? symbol, AstNode node, ImmutableDictionary<string, Symbol> env) => symbol switch
        {
            Symbol.Let { Statement: { TypeAnnotation: null } let } =>
                !ReferenceEquals(let.Value, node) && DeclaredReceiver(let.Value, env),
            Symbol.LambdaParam { Lambda: var lambda } => !_inferredParameters.Contains(lambda),
            Symbol.ArmBinder { Binder: var binder } =>
                !_binderSubjects.TryGetValue(binder, out var subject) || DeclaredReceiver(subject, env),
            _ => true,
        };

        private bool DeclaredPath(IReadOnlyList<string> parts, AstNode node, ImmutableDictionary<string, Symbol> env)
        {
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
                ShapeDecl shape => (shape.Fields, shape.TypeParams),
                EntityDecl entity => (entity.Fields, entity.TypeParams),
                _ => (null, null),
            };
            if (fields is null || parameters is null) return true;
            return parameters.Count > 0
                && (fields.FirstOrDefault(field => field.Name == member) is not { } declared || NamesAny(declared.Type, parameters));
        }

        private static bool NamesAny(TypeRef type, IReadOnlyList<string> names) =>
            names.Contains(type.Name, StringComparer.Ordinal) || type.TypeArgs.Any(argument => NamesAny(argument, names));

        private bool KeepsElement(CallExpr call) =>
            CalledFunction(call) is null && IntrinsicMember(call.Target) is { Name: var name, Receiver: not null }
            && IntrinsicCallSignatures.CollectionOperation(name) is
                { ResultKind: CollectionResultKind.Receiver or CollectionResultKind.Walk };

        private static AstNode? ReceiverOf(AstNode target) => target switch
        {
            MemberAccessExpr member => member.Object,
            QualifiedIdentifierExpr { Parts.Count: 2 } path => new IdentifierExpr(path.Parts[0], path.Location),
            QualifiedIdentifierExpr { Parts.Count: > 2 } path =>
                new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
            _ => null,
        };

        private readonly HashSet<LambdaExpr> _inferredParameters = new(ByReference.Instance);

        private void Parameterised(LambdaExpr callback, bool declared)
        {
            if (declared) _inferredParameters.Remove(callback);
            else _inferredParameters.Add(callback);
        }

        private static bool OpenBuilder(AstNode receiver) => receiver switch
        {
            ListExpr { Elements.Count: 0 } => true,
            ConstructExpr map when OpenMap(map) && map.Assignments.Count == 0 => true,
            CallExpr { Target: MemberAccessExpr { Object: var inner } } call
                when CalledMember(call.Target) is "add" or "set" => OpenBuilder(inner),
            _ => false,
        };

        public bool PinUnfinishedLets(AstNode root, Dictionary<LetStatement, BoundType> pins, HashSet<LetStatement> written,
            HashSet<LetStatement> settled)
        {
            if (_unfinishedLets.Count == 0 && _readMerges.Count == 0) return false;
            var uses = new Dictionary<LetStatement, List<(AstNode Site, BoundType Type)>>(ByReference.Instance);
            var peers = new HashSet<AstNode>(ByReference.Instance);
            var open = new HashSet<LetStatement>(ByReference.Instance);
            var unfinished = new HashSet<LetStatement>(_unfinishedLets, ByReference.Instance);
            var origins = new Dictionary<LetStatement, LetStatement>(ByReference.Instance);
            LetStatement Origin(LetStatement let)
            {
                var path = new List<LetStatement>();
                var at = let;
                while (!origins.ContainsKey(at) && ChainedLet(at, unfinished) is { } source) { path.Add(at); at = source; }
                var origin = origins.TryGetValue(at, out var known) ? known : at;
                origins[at] = origin;
                foreach (var link in path) origins[link] = origin;
                return origin;
            }
            // A use that waits stops a peer of any `let` of its chain.
            var waiting = new Dictionary<LetStatement, List<AstNode>>(ByReference.Instance);
            var frames = new List<(ConstructExpr Holder, AstNode Field)>();
            var waits = new List<(LetStatement Let, LetStatement Other)>();
            // The `let`s whose value holds a use that waits.
            var enclosing = new List<LetStatement>();
            var holding = new HashSet<LetStatement>(ByReference.Instance);
            IEnumerable<LetStatement> Inside(AstNode value) => value is ConstructExpr inner
                ? inner.Assignments.Where(assignment => _givenByPeers.Contains(assignment.Value)).SelectMany(assignment => Inside(assignment.Value))
                : EvidenceLets(value);
            var parametersAt = new Dictionary<AstNode, HashSet<string>>(ByReference.Instance);
            var evidenceAt = new Dictionary<AstNode, List<LetStatement>>(ByReference.Instance);
            HashSet<string> ParametersAt(ConstructExpr holder, AstNode value) => parametersAt.TryGetValue(value, out var known)
                ? known : parametersAt[value] = new HashSet<string>(FieldParameters(holder, value), StringComparer.Ordinal);
            IEnumerable<LetStatement> Waited(LetStatement let, AstNode beside) =>
                (evidenceAt.TryGetValue(beside, out var known) ? known : evidenceAt[beside] = Inside(beside).Where(unfinished.Contains).ToList())
                .Where(other => !ReferenceEquals(other, let));
            void Visit(AstNode node, AstNode? parent, AstNode? grandparent, bool givenByPeers, ConstructExpr? construct)
            {
                var framed = _givenByPeers.Contains(node) && construct is not null;
                if (framed) frames.Add((construct!, node));
                if (node is LetStatement statement) enclosing.Add(statement);
                givenByPeers |= _givenByPeers.Contains(node);
                if (node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.Let { Statement: var let }
                    && (_unfinishedLets.Any(candidate => ReferenceEquals(candidate, let))
                        || _readMerges.Any(candidate => ReferenceEquals(candidate, let))))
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
                                frame.Holder.Assignments.Where(other => !ReferenceEquals(other.Value, frame.Field)
                                    && ParametersAt(frame.Holder, other.Value).Overlaps(ParametersAt(frame.Holder, frame.Field)))
                                .SelectMany(other => Waited(let, other.Value)))
                            .Concat(parent is BinaryExpr { Operator: "==" or "!=" } equality
                                ? Waited(let, ReferenceEquals(equality.Left, node) ? equality.Right : equality.Left) : [])
                            .Concat(parent is MemberAccessExpr { MemberName: "add" or "set" } && grandparent is CallExpr call
                                ? call.Arguments.SelectMany(argument => Waited(let, argument)) : [])
                            .ToList();
                        if (waited.Count > 0)
                        {
                            (waiting.TryGetValue(Origin(let), out var sites) ? sites : waiting[Origin(let)] = []).Add(node);
                            holding.UnionWith(enclosing);
                        }
                        waits.AddRange(waited.Select(other => (let, other)));
                    }
                }
                var inner = node as ConstructExpr ?? construct;
                foreach (var child in AstWalk.Children(node)) Visit(child, node, parent, givenByPeers, inner);
                if (framed) frames.RemoveAt(frames.Count - 1);
                if (node is LetStatement) enclosing.RemoveAt(enclosing.Count - 1);
            }
            Visit(root, null, null, false, null);
            foreach (var let in _readMerges.Where(uses.ContainsKey))
                foreach (var merge in ReadMerges(let.Value))
                    _typed.RecordReadMerge(merge);
            var chainOf = new Dictionary<LetStatement, LetStatement>(ByReference.Instance);
            var chains = new Dictionary<LetStatement, (List<LetStatement> Members, List<(AstNode Site, BoundType Type)> Uses)>(ByReference.Instance);
            foreach (var chain in _unfinishedLets.GroupBy<LetStatement, LetStatement>(Origin, ByReference.Instance).Where(chain => chain.Skip(1).Any()))
            {
                var links = new HashSet<AstNode>(chain.Select(member => member.Value), ByReference.Instance);
                var shared = chain.SelectMany(member => uses.TryGetValue(member, out var list) ? list : [])
                    .Where(use => !links.Contains(use.Site))
                    .OrderBy(use => use.Site.Location.Line).ThenBy(use => use.Site.Location.Column).ToList();
                if (DistinctTypes(shared).Count < 2) continue;
                chains[chain.Key] = (chain.ToList(), shared);
                foreach (var member in chain) chainOf[member] = chain.Key;
            }
            // Only a new pin is progress, so the rounds reach a fixed point.
            bool Pin(LetStatement let, BoundType pin, bool atTwoTypes, bool settles)
            {
                var progress = !pins.TryGetValue(let, out var pinned) || !ModuleAnalysis.SameType(pinned, pin);
                pins[let] = pin;
                if (atTwoTypes) written.Add(let);
                else if (settles) settled.Add(let);
                return progress;
            }
            var found = false;
            var deferred = new List<(LetStatement Let, BoundType Pin, bool AtTwoTypes, AstNode Site)>();
            foreach (var let in _unfinishedLets)
            {
                var inChain = chainOf.TryGetValue(let, out var first);
                if (inChain && !ReferenceEquals(first, let)) continue;
                var list = inChain ? chains[let].Uses : uses.TryGetValue(let, out var own) ? own : null;
                if (list is null) continue;
                var distinct = DistinctTypes(list);
                if ((distinct.Count == 1 ? distinct[0].Type : WrittenType(list, peers)) is { } pin)
                {
                    var typing = Typing(list, peers);
                    if (peers.Contains(typing.Site) && waiting.TryGetValue(Origin(let), out var sites)
                        && sites.Any(site => (site.Location.Line, site.Location.Column).CompareTo((typing.Site.Location.Line, typing.Site.Location.Column)) < 0)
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
                        _typed.RecordUsedAtTwoTypes(member.Value);
                else
                    for (var link = let; link is not null; link = ChainedLet(link, unfinished))
                        _typed.RecordUsedAtTwoTypes(link.Value);
                var at = _holes.FindIndex(hole => ReferenceEquals(hole.Node, origin.Value));
                if (at >= 0) Retract(at, at + 1);
                if (SiblingJoin(list.Select(use => (use.Site, use.Type)).ToList(), _analysis) is { } refusal)
                {
                    var previous = _holes.FindIndex(hole => ReferenceEquals(hole.Node, refusal.Other));
                    if (previous >= 0) Retract(previous, previous + 1);
                    Hole(refusal.Other, SiblingJoinMessage(refusal.Pair), DiagnosticCodes.DistinctAliasMixing);
                    Hole(origin.Value, null);
                    continue;
                }
                Hole(origin.Value, $"`{TrulicExpressionFormatter.Format(origin.Value)}` is used as "
                    + string.Join(" and as ", distinct.Take(2).Select(use =>
                        $"`{use.Type.Name.Format()}` at {use.Site.Location.Line}:{use.Site.Location.Column}"))
                    + $", which are not one type. State it: `let {origin.Name}: … = …`");
            }
            if (found) return true;
            // A `let` whose value names another unfinished `let` waits with it.
            void Named(LetStatement owner, AstNode node)
            {
                if (node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.Let { Statement: var other }
                    && !ReferenceEquals(other, owner) && unfinished.Contains(other))
                    waits.Add((owner, other));
                foreach (var child in AstWalk.Children(node)) Named(owner, child);
            }
            foreach (var let in _unfinishedLets) Named(let, let.Value);
            var group = new Dictionary<LetStatement, LetStatement>(ByReference.Instance);
            LetStatement Group(LetStatement let) => group.TryGetValue(let = Origin(let), out var up) && !ReferenceEquals(up, let) ? group[let] = Group(up) : let;
            foreach (var (let, other) in waits) if (!ReferenceEquals(Group(let), Group(other))) group[Group(let)] = Group(other);
            foreach (var connected in deferred.GroupBy(each => Group(each.Let), ByReference.Instance))
                foreach (var (let, pin, atTwoTypes, _) in connected.OrderBy(each => holding.Contains(each.Let)).ThenBy(each => each.Site.Location.Line).ThenBy(each => each.Site.Location.Column))
                    if (Pin(let, pin, atTwoTypes, settles: false)) { found = true; break; }
            return found;
        }

        private static List<(AstNode Site, BoundType Type)> DistinctTypes(List<(AstNode Site, BoundType Type)> uses)
        {
            var distinct = new List<(AstNode Site, BoundType Type)>();
            foreach (var use in uses)
                if (!distinct.Any(seen => ModuleAnalysis.SameType(seen.Type, use.Type)))
                    distinct.Add(use);
            return distinct;
        }

        private BoundType? WrittenType(List<(AstNode Site, BoundType Type)> uses, HashSet<AstNode> peers)
        {
            var typing = Typing(uses, peers);
            foreach (var use in uses)
                if (!ModuleAnalysis.SameType(use.Type, typing.Type) && SiblingJoin([typing, use], _analysis) is null)
                    return null;
            return typing.Type;
        }

        private IEnumerable<string> FieldParameters(ConstructExpr construct, AstNode value)
        {
            static IEnumerable<string> Parameters(BoundType type) =>
                type.Identity is BoundTypeIdentity.TypeParameter parameter ? [parameter.Name] : type.TypeArguments.SelectMany(Parameters);
            var fields = GenericBraceVariant(construct, null) is { } variant ? GenericPayloadOf(variant) : _analysis.ConstructFields(construct.Type);
            return construct.Assignments.FirstOrDefault(assignment => assignment.Path.Count == 1 && ReferenceEquals(assignment.Value, value)) is { } at
                && fields?.FirstOrDefault(declared => declared.Name == at.Path[0]) is { } field && _analysis.BindType(field.Type) is { } type
                ? Parameters(type)
                : [];
        }

        private static (AstNode Site, BoundType Type) Typing(List<(AstNode Site, BoundType Type)> uses, HashSet<AstNode> peers)
        {
            var typing = uses.FirstOrDefault(use => !peers.Contains(use.Site));
            return typing.Site is null ? uses[0] : typing;
        }

        public IEnumerable<LetStatement> EvidenceLets(AstNode value) => value switch
        {
            IdentifierExpr when _typed.SymbolOf(value) is Symbol.Let { Statement: var let } => [let],
            ListExpr list => list.Elements.SelectMany(EvidenceLets),
            SomeExpr some => EvidenceLets(some.Value),
            IfExpr or MatchExpr or TableExpr => ResultFlow.Leaves(value).SelectMany(EvidenceLets),
            _ => [],
        };

        private LetStatement? ChainedLet(LetStatement let, HashSet<LetStatement> unfinished) =>
            let.Value is IdentifierExpr && _typed.SymbolOf(let.Value) is Symbol.Let { Statement: var source }
            && !ReferenceEquals(source, let) && unfinished.Contains(source)
                ? source
                : null;

        public List<(string Name, AstNode Site, BoundType Type)> ParameterUses(AstNode root, HashSet<string> names)
        {
            var found = new List<(string, AstNode, BoundType)>();
            void Visit(AstNode node, AstNode? parent, AstNode? grandparent)
            {
                if (node is IdentifierExpr id && names.Contains(id.Name) && _typed.SymbolOf(node) is Symbol.Parameter
                    && UseType(node, parent, grandparent) is { } type)
                    found.Add((id.Name, node, type));
                foreach (var child in AstWalk.Children(node)) Visit(child, node, parent);
            }
            Visit(root, null, null);
            return found;
        }

        private BoundType? UseType(AstNode use, AstNode? parent, AstNode? grandparent)
        {
            if (_expectedAt.TryGetValue(use, out var slot) && !Unfinished(slot)) return slot;
            if (parent is MemberAccessExpr { MemberName: "add" } member && ReferenceEquals(member.Object, use)
                && grandparent is CallExpr { Arguments: [var item] } call && ReferenceEquals(call.Target, member)
                && _typed.TypeOf(item) is { } element && !Unfinished(element))
                return _analysis.BuiltInType("List", [element], use.Location);
            if (parent is MemberAccessExpr { MemberName: "set" } setter && ReferenceEquals(setter.Object, use)
                && grandparent is CallExpr { Arguments: [var key, var value] } setCall && ReferenceEquals(setCall.Target, setter)
                && _typed.TypeOf(key) is { } keyType && !Unfinished(keyType)
                && _typed.TypeOf(value) is { } valueType && !Unfinished(valueType))
                return _analysis.BuiltInType("Map", [keyType, valueType], use.Location);
            if (parent is BinaryExpr { Operator: "==" or "!=" } equality
                && _typed.TypeOf(ReferenceEquals(equality.Left, use) ? equality.Right : equality.Left) is { } other
                && !Unfinished(other))
                return other;
            return null;
        }

        private readonly ModuleAnalysis _analysis = typer._analysis;
        private readonly BoundFacts _typed = typer._typed;
        private BoundSite? _current;
        private readonly Dictionary<LambdaExpr, BoundType?> _lambdaHints = new(LambdaByReference.Instance);
        private readonly Dictionary<AstNode, BoundType> _foldAccumulators = new(ByReference.Instance);

        private readonly Dictionary<AstNode, BoundType> _mappedLists = new(ByReference.Instance);

        private readonly Dictionary<AstNode, BoundType> _genericRowInstances = new(ByReference.Instance);

        private readonly HashSet<AstNode> _callTargets = new(ByReference.Instance);

        private static bool SlotBuiltSeed(AstNode seed) =>
            LiteralShapes.IsIntegerLiteralSeed(seed) || NumericNarrowingAnalyzer.SeedTakesTheSlot(seed);

        private BoundType? FoldAccumulator(CallExpr fold, AstNode seed, BoundType? expected, BoundType? receiver)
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
        private readonly Dictionary<LambdaExpr, BoundType> _lambdaResults = new(LambdaByReference.Instance);

        private readonly Dictionary<AstNode, string> _unpinnedVariants = new(ByReference.Instance);

        private readonly HashSet<AstNode> _twoReadings = new(ByReference.Instance);
        private readonly record struct ReportedHole(AstNode Node, string? Message, string Code, bool BranchJoin = false);
        private readonly List<ReportedHole> _holes = [];
        private readonly HashSet<AstNode> _holeNodes = new(ByReference.Instance);

        private bool ForeignBareVariant(AstNode node, BoundType? expected) =>
            expected is not null
            && (node switch
            {
                IdentifierExpr id => typer._typed.SymbolOf(id) as Symbol.Variant,
                CallExpr { Target: IdentifierExpr target } => typer._typed.SymbolOf(target) as Symbol.Variant,
                ConstructExpr { Type.Name: var name } construct when !name.Contains('.')
                    && _analysis.ConstructType(construct.Type) is null => typer.VariantOf(name, null) as Symbol.Variant,
                _ => null,
            }) is { } variant
            && _analysis.VariantDomainOf(expected, typer.InjectionScope) is { } domain
            && !domain.Declares(variant.Name);

        private IReadOnlyList<FieldDecl>? PayloadOf(Symbol.Variant variant) =>
            _analysis.VariantDomainOf(variant.Owner, typer.InjectionScope)?.PayloadOf(variant.Name) is { Count: > 0 } payload
                ? payload
                : null;

        private void PayloadHole(AstNode node, IReadOnlyList<FieldDecl> payload)
        {
            var spelled = TrulicExpressionFormatter.Format(node);
            var written = payload.Count == 1
                ? $"{spelled}(…)"
                : $"{spelled} {{ {string.Join(", ", payload.Select(f => $"{f.Name}: …"))} }}";
            Hole(node, $"`{spelled}` carries a payload, so it is no value on its own: write `{written}`");
        }

        private bool ReadsAnUnimportedField(AstNode node)
        {
            (BoundType? Owner, string? Name) read = node switch
            {
                MemberAccessExpr access => (_typed.TypeOf(access.Object), access.MemberName),
                _ when _typed.SymbolOf(node) is Symbol.Member member => (member.Owner, member.Name),
                _ => (null, null),
            };
            var (owner, name) = read;
            return owner?.Identity is BoundTypeIdentity.Declared declared
                && string.Equals(declared.ModuleName, _analysis.Module.Name, StringComparison.Ordinal)
                && _analysis.Module.Declarations.Any(declaration => declaration switch
                {
                    ShapeDecl shape => shape.Name == declared.Name && shape.Fields.Any(f => f.Name == name
                        && ImportSuggestions.IsUnimported(f.Type.Name, _analysis)),
                    EntityDecl entity => entity.Name == declared.Name && entity.Fields.Any(f => f.Name == name
                        && ImportSuggestions.IsUnimported(f.Type.Name, _analysis)),
                    _ => false,
                });
        }

        private void Hole(AstNode node, string? message, string code = DiagnosticCodes.TypeNotInferred, bool branchJoin = false)
        {
            if (_holeNodes.Add(node)) _holes.Add(new(node, message, code, branchJoin));
        }

        private void SlotHole(AstNode node, (string Code, string Message) refusal)
        {
            Hole(node, refusal.Message, refusal.Code);
            if (refusal.Code is DiagnosticCodes.ScalarSlotTypeMismatch or DiagnosticCodes.DeclaredTypeMismatch) _slotRefusals.Add(node);
        }

        private readonly HashSet<AstNode> _slotRefusals = new(ByReference.Instance);

        public bool IsSlotRefusal(AstNode node) => _slotRefusals.Contains(node);

        private readonly HashSet<AstNode> _mapJoins = new(ByReference.Instance);

        private readonly Dictionary<AstNode, List<string>> _moreSiblingRefusals = new(ByReference.Instance);

        private void SiblingHole(AstNode node, string message)
        {
            if (_holeNodes.Add(node))
            {
                _holes.Add(new(node, message, DiagnosticCodes.DistinctAliasMixing));
                return;
            }
            var held = _holes.FindIndex(hole => ReferenceEquals(hole.Node, node));
            if (_holes[held].Code != DiagnosticCodes.DistinctAliasMixing || _holes[held].Message == message)
                return;
            if (!_moreSiblingRefusals.TryGetValue(node, out var more))
                _moreSiblingRefusals[node] = more = [];
            if (!more.Contains(message, StringComparer.Ordinal))
                more.Add(message);
        }

        private string? SubjectPathOf(AstNode operand, ImmutableDictionary<string, Symbol> env)
        {
            var parts = operand switch
            {
                IdentifierExpr id => [id.Name],
                QualifiedIdentifierExpr path => path.Parts,
                _ => null,
            };
            return parts is [var head, ..]
                && typer.ReadsSubjectMember(head, env)
                && _typed.SymbolOf(operand) is Symbol.Field or Symbol.Member
                    ? string.Join(".", parts)
                    : null;
        }

        private void BooleanCondition(AstNode node, BoundType? type, string clause)
        {
            if (type is null
                || _analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" })
                return;
            var message = $"{char.ToUpperInvariant(clause[0])}{clause[1..]} must be a `Boolean`, but "
                + (clause == "an `if` condition" && ResultFlow.Branches(node)
                    ? $"this expression has the type `{type.Name.Format()}`"
                    : $"`{TrulicExpressionFormatter.Format(node)}` has the type `{type.Name.Format()}`");
            var misfit = _holes.FindIndex(hole => ReferenceEquals(hole.Node, node)
                && hole.Code == DiagnosticCodes.ScalarSlotTypeMismatch);
            if (misfit >= 0)
                _holes[misfit] = new(node, message, DiagnosticCodes.TypeMismatch);
            else
                Hole(node, message, DiagnosticCodes.TypeMismatch);
        }

        private void UnpinnedNotesWithin(IReadOnlyList<AstNode> elements)
        {
            for (var i = 0; i < _holes.Count; i++)
                if (_holes[i].Message is { } message && _unpinnedVariants.TryGetValue(_holes[i].Node, out var note) && message == note
                    && !_mapJoins.Contains(_holes[i].Node) && !_ownJoinRefusals.Contains(_holes[i].Node)
                    && _holes[i].Node is not ConstructExpr { Assignments.Count: 0 }
                    && elements.Any(element => ReferenceEquals(element, _holes[i].Node) || Holds(element, _holes[i].Node, 0, int.MaxValue)))
                {
                    _holes[i] = _holes[i] with { Message = null };
                    _followers.Add(_holes[i].Node);
                }
        }

        private void UnpinnedNotesFollow(int start)
        {
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Message is { } message && _unpinnedVariants.TryGetValue(_holes[i].Node, out var note) && message == note)
                {
                    _holes[i] = _holes[i] with { Message = null };
                    _followers.Add(_holes[i].Node);
                }
        }

        private void Retract(int start, int end)
        {
            for (var i = end - 1; i >= start; i--)
            {
                _holeNodes.Remove(_holes[i].Node);
                _declarationHoles.Remove(_holes[i].Node);
                _moreSiblingRefusals.Remove(_holes[i].Node);
                _evidenceRefusals.Remove(_holes[i].Node);
                _holes.RemoveAt(i);
            }
        }

        private readonly HashSet<AstNode> _followers = new(ByReference.Instance);

        private readonly Dictionary<AstNode, string> _payloadSlots = new(ByReference.Instance);

        private HashSet<AstNode>? _writtenMapReceivers;

        private bool Follows(AstNode node) => _typed.HasSiblingRefusalBelow(node, _analysis) || (_typed.SymbolOf(node) switch
        {
            Symbol.Let let => _holeNodes.Contains(let.Statement.Value) || _holeNodes.Contains(let.Statement),
            Symbol.ArmBinder binder => _holeNodes.Contains(binder.Binder) || _followers.Contains(binder.Binder),
            Symbol.LambdaParam parameter => _holeNodes.Contains(parameter.Lambda),
            Symbol.Parameter { Name: var name } => _current is { } site
                && site.Types.TryGetValue(name, out var declared) && _analysis.BindType(declared) is null,
            // A transition's field (#744) the same way: its declared type.
            Symbol.Field { Name: var field } => _current is { } fieldSite
                && fieldSite.Types.TryGetValue(field, out var fieldType) && _analysis.BindType(fieldType) is null,
            _ => false,
        });

        private bool JoinRefusedAtItsInstance(AstNode node, bool beside = false)
        {
            if (!ResultFlow.Branches(node) || typer._reach.Nested.Contains(Unwrap(node))) return false;
            return JoinTypes(BranchResults(node), _typed.TypeOf, _typed, _analysis) is { } joined
                && joined.All(part => part.Value is not null || beside && Empty(part.Key)) && Agreed(joined) is null
                && Unread(node);
        }

        private bool HoldsAnOwnJoinRefusal(AstNode node) => _ownJoinRefusals.Contains(Unwrap(node)) || Unwrap(node) switch
        {
            SomeExpr some => HoldsAnOwnJoinRefusal(some.Value),
            ListExpr list => list.Elements.Any(HoldsAnOwnJoinRefusal),
            ConstructExpr map when OpenMap(map) => map.Assignments.Any(entry => HoldsAnOwnJoinRefusal(entry.Value)),
            _ => false,
        };

        private bool JoinsAsItsControl(ConstructExpr construct, int start, Func<FieldAssignment, BoundType?>? declared = null)
        {
            var recorded = new List<AstNode>();
            foreach (var assignment in construct.Assignments)
                if (JoinRefusedAtItsInstance(assignment.Value, beside: true))
                {
                    _ownJoinRefusals.Add(Unwrap(assignment.Value));
                    recorded.Add(Unwrap(assignment.Value));
                }
            if (!construct.Assignments.Any(assignment => HoldsAnOwnJoinRefusal(assignment.Value))) return false;
            if (!construct.Assignments.Any(assignment => Typeless(assignment.Value)
                    || declared?.Invoke(assignment) is { } type && recorded.Contains(Unwrap(assignment.Value)) && !Fits(assignment.Value, type)))
                return true;
            _ownJoinRefusals.ExceptWith(recorded);
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Message is not null && Follows(_holes[i].Node) && JoinRefusedAtItsInstance(_holes[i].Node))
                    _followers.Add((_holes[i] = _holes[i] with { Message = null }).Node);
            return false;
        }

        private bool Typeless(AstNode value) => !HoldsAnOwnJoinRefusal(value) && _typed.RefusedInstance(value) is null
            && ((_typed.TypeOf(value) is not { } type || MentionsAParameter(type)) && _typed.HasSiblingRefusalBelow(value, _analysis)
                || AstWalk.Children(value).Any(Typeless));

        private bool Fits(AstNode value, BoundType declared)
        {
            var container = _analysis.ResolveBaseType(declared)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } && name is "List" or "Option" or "Map" ? name : null;
            bool Each(AstNode result) => ResultFlow.Branches(Unwrap(result)) ? BranchResults(result).All(Each)
                : container is null || _typed.TypeOf(result) is { } type
                    && _analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var held } } && held == container;
            return Each(value);
        }

        private BoundType? FieldEvidence(AstNode value, BoundType declared, bool asControl, bool shape = false) =>
            !asControl ? _typed.TypeOf(value) ?? (_instancesAsBefore.TryGetValue(Unwrap(value), out var before) ? before : null)
                : HoldsAnOwnJoinRefusal(value) ? (shape && ResultFlow.Branches(Unwrap(value)) && Fits(value, declared) ? declared : null)
                : _typed.TypeOf(value) ?? (_typed.RefusedInstance(value) is var (_, first) && !MentionsAParameter(first) ? first : null);

        private readonly Dictionary<AstNode, BoundType> _instancesAsBefore = new(ByReference.Instance);

        private BoundType? InstanceAsBefore(ConstructExpr construct, IReadOnlyList<FieldDecl>? fields,
            (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner) generic)
        {
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            foreach (var assignment in construct.Assignments)
                if (assignment.Path.Count == 1
                    && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } fieldType
                    && (_typed.TypeOf(assignment.Value) ?? (_instancesAsBefore.TryGetValue(Unwrap(assignment.Value), out var held) ? held : null)) is { } value)
                    ModuleAnalysis.BindTypeParameters(fieldType, value, generic.Module, generic.Name, bindings);
            return generic.Parameters.All(parameter => bindings.TryGetValue(parameter, out var types) && types is [var type] && !MentionsAParameter(type))
                ? _analysis.Relocate(generic.Owner with { TypeArguments = [.. generic.Parameters.Select(parameter => bindings[parameter][0])] }, construct.Location)
                : null;
        }

        private void UnpinnedAsItsControl(ConstructExpr construct, int start, bool asControl, Func<string> note)
        {
            if (!asControl) return;
            _unpinnedVariants[construct] = note();
            _ownJoinRefusals.Add(construct);
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Code != DiagnosticCodes.DistinctAliasMixing && !_slotRefusals.Contains(_holes[i].Node))
                    _followers.Add((_holes[i] = _holes[i] with { Message = null }).Node);
        }

        private bool Unread(AstNode merge)
        {
            if (typer._reach.Received.Contains(Unwrap(merge))) return false;
            if (typer._readsKnown) return !_typed.IsReadMerge(merge);
            if (!typer._reach.Named.Contains(Unwrap(merge))) return true;
            DeferredUnread = true;
            return false;
        }

        internal static (HashSet<AstNode> Named, HashSet<AstNode> Received, HashSet<AstNode> Nested) Reach(AstNode root)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var lets = new List<LetStatement>();
            var received = new HashSet<AstNode>(ByReference.Instance);
            var nested = new HashSet<AstNode>(ByReference.Instance);
            var methods = new HashSet<AstNode>(ByReference.Instance);
            var results = new HashSet<AstNode>(ByReference.Instance);
            var fields = new HashSet<AstNode>(ByReference.Instance);
            void Visit(AstNode node, bool off, bool held, bool inField, bool inResult)
            {
                if (node is IdentifierExpr name) names.Add(name.Name);
                if (node is LetStatement let) lets.Add(let);
                if (node is CallExpr call) methods.Add(call.Target);
                if (node is ConstructExpr construct && !OpenMap(construct)) fields.UnionWith(construct.Assignments.Select(field => field.Value));
                inField |= fields.Contains(node);
                inResult |= results.Contains(node);
                held |= results.Contains(node) && received.Contains(node);
                if (off || held) received.Add(node);
                if (inField && inResult) nested.Add(node);
                if (node is IfExpr or MatchExpr or TableExpr)
                    foreach (var result in BranchResults(node).Select(result => result is Block block ? block.TrailingExpr : result).OfType<AstNode>().Select(Unwrap))
                    {
                        results.Add(result);
                        if (off || held) received.Add(result);
                    }
                foreach (var child in AstWalk.Children(node))
                    Visit(child, node is MemberAccessExpr access && ReferenceEquals(child, access.Object) && !methods.Contains(access), node switch
                    {
                        ConstructExpr => off || held,
                        FieldAssignment field => held && ReferenceEquals(child, field.Value),
                        ListExpr or SomeExpr => held,
                        _ => false,
                    }, inField, inResult);
            }
            Visit(root, false, false, false, false);
            return (new(lets.Where(let => names.Contains(let.Name)).SelectMany(let => ReadMerges(let.Value)), ByReference.Instance), received, nested);
        }

        public bool DeferredUnread { get; private set; }

        private bool NamesAType(AstNode node) =>
            node is IdentifierExpr { Name: var name }
            && _typed.SymbolOf(node) switch
            {
                Symbol.BuiltIn => true,
                Symbol.Declaration declaration => typer.FunctionNamed(declaration.Module, declaration.Name) is null,
                _ => false,
            }
            && _analysis.BindType(TypeRef.Simple(name, node.Location)) is not null;

        private static bool ReadsAnOldSpelling(AstNode node) => node switch
        {
            QualifiedIdentifierExpr path => path.Parts.Skip(1).Any(part => MemberSpellings.CurrentOf(part) is not null),
            MemberAccessExpr member => MemberSpellings.CurrentOf(member.MemberName) is not null,
            _ => false,
        };

        public IEnumerable<(AstNode Node, bool Cascade)> Holes() =>
            _holes.Select(hole => (hole.Node, hole.Message is null || CausedBeneath(hole.Node)));

        public IEnumerable<(AstNode Node, string Message, string Code, bool BranchJoin)> Causes()
        {
            foreach (var (node, message, code, branchJoin) in _holes)
            {
                // A map a read gives its type has no join (§3.3.1).
                if (message is null || CausedBeneath(node) || _mapJoins.Contains(node) && _typed.IsReadMerge(node)) continue;
                yield return (node, message, code, branchJoin);
                if (code == DiagnosticCodes.DistinctAliasMixing && _moreSiblingRefusals.TryGetValue(node, out var more))
                    foreach (var other in more)
                        yield return (node, other, code, false);
            }
        }

        public bool RefusesAsAnotherDeclaration(AstNode node) => _declarationHoles.Contains(node);

        public bool IsItsOwnCause(AstNode node) => _ownCauses.Contains(node) || _evidenceRefusals.Contains(node);

        private readonly HashSet<AstNode> _evidenceRefusals = new(ByReference.Instance);

        private readonly HashSet<AstNode> _ownCauses = new(ByReference.Instance);

        private readonly HashSet<AstNode> _declarationHoles = new(ByReference.Instance);

        private void DeclarationHole(AstNode node, (string Code, string Message) refusal)
        {
            if (_holeNodes.Contains(node)) return;
            Hole(node, refusal.Message, refusal.Code);
            _declarationHoles.Add(node);
        }

        private void RetractDeclarationHolesHeldBy(AstNode holder)
        {
            foreach (var node in _declarationHoles.Where(node => Holds(holder, node, 0)).ToList())
            {
                _holes.RemoveAll(hole => ReferenceEquals(hole.Node, node));
                _holeNodes.Remove(node);
                _declarationHoles.Remove(node);
            }
        }

        private bool UnpinnedBeneath(AstNode node) =>
            _unpinnedVariants.ContainsKey(node) || AstWalk.Children(node).Any(UnpinnedBeneath);

        private bool HoleBeneath(AstNode node) =>
            _holeNodes.Contains(node) || AstWalk.Children(node).Any(HoleBeneath);

        private bool CausedBeneath(AstNode node) =>
            AstWalk.Children(node).Any(_mapJoins.Contains(node) || _ownJoinRefusals.Contains(node) ? JoinCauseBeneath : HoleBeneath);

        private readonly HashSet<AstNode> _letValues = new(ByReference.Instance);

        private readonly HashSet<AstNode> _ownJoinRefusals = new(ByReference.Instance);

        private bool JoinFailsBelow(AstNode node) =>
            node is ListExpr { Elements.Count: > 1 } list && _typed.TypeOf(list) is null
                && list.Elements.All(element => _typed.TypeOf(element) is not null)
            || node is IfExpr or MatchExpr or TableExpr && _typed.JoinAt(node) is { Agrees: false, Unknown: false }
            || _mapJoins.Contains(node)
            || AstWalk.Children(node).Any(JoinFailsBelow);

        private bool JoinCauseBeneath(AstNode node) =>
            _holes.Exists(hole => ReferenceEquals(hole.Node, node) && hole.Message is not null
                && !_slotRefusals.Contains(node) && hole.Code != DiagnosticCodes.DistinctAliasMixing)
            || AstWalk.Children(node).Any(JoinCauseBeneath);

        public void Root(AstNode node, ImmutableDictionary<string, Symbol> env)
        {
            switch (node)
            {
                case Block:
                    Statement(node, ref env, returnSlot);
                    return;
                case LetStatement or ReturnStatement or RejectStatement or EmitStatement
                    or IfStatement or ExprStatement:
                    Statement(node, ref env, null);
                    return;
                case FieldAssignment field when typer._typed.TryGetFieldOwner(field, out var owner):
                    Assignment(field, env, owner);
                    return;
                case FieldAssignment or IndexedFieldAssignment:
                    foreach (var child in AstWalk.Children(node))
                        Value(child, env, null);
                    return;
                default:
                    Value(node, env, null);
                    return;
            }
        }

        private void ScopeLet(LetStatement let, AstNode? next)
        {
            // A `let` has no site of its own; its value stands in the scope after the one before.
            if (next is LetStatement following) next = following.Value;
            if (next is null || let.TypeAnnotation is not null && !ReferenceEquals(let, typer._unannotated)
                || sites.FindSyntactic(next) is not { } before)
                return;
            var syntactic = SiteIndex.ScopeTypeOf(before, let.Name);
            // A value that reads a retyped `let` reads it at its type.
            var reread = ReadsARetypedLet(let.Value);
            if (reread && sites.Reinferred(let) is { } again) syntactic = again;
            var recorded = _typed.TypeOf(let);
            var refused = HoldsARefusedConstruction(let.Value, throughMaps: false);
            var inAMap = !refused && HoldsARefusedConstruction(let.Value);
            if (syntactic is null
                    ? pins.ContainsKey(let) || !(ResultFlow.Branches(let.Value) || let.Value is ListExpr)
                      || !refused && (recorded is not { TypeArguments.Count: > 0 } || UnfinishedWithin(recorded))
                    : syntactic.Bind(_analysis) is not { } bound || !UnfinishedWithin(bound))
            {
                if (reread && !(sites.Lets.TryGetValue((let.Location, let.Name), out var earlier) && sites.SameScopeType(earlier, syntactic)))
                    sites.Retype(let, syntactic);
                return;
            }
            // A value the pass leaves without a type for a name it reads has none either.
            var type = _untyped.Contains(let.Value) ? null
                // A `let` a use types keeps the scope its syntax reads (§3.3.1).
                : pins.ContainsKey(let) ? syntactic
                : refused ? (recorded is null ? syntactic
                    : typer._readRefused.Contains(let) && !UnfinishedWithin(recorded) ? ScopeType.Of(recorded) : null)
                : inAMap ? syntactic
                : recorded is not null && !UnfinishedWithin(recorded) ? ScopeType.Of(recorded)
                : UnpinnedBeneath(let.Value) ? (IsBuiltInContainer(syntactic is not null ? syntactic.Bind(_analysis) : recorded)
                    && !ResultFlow.Leaves(let.Value).Any(_unpinnedVariants.ContainsKey) ? Holder(let) : null)
                : syntactic;
            ScopeType? Holder(LetStatement holder)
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
            var current = sites.Lets.TryGetValue((let.Location, let.Name), out var scoped) ? scoped : syntactic;
            if (!sites.SameScopeType(current, type))
                sites.Retype(let, type);
        }

        private bool IsBuiltInContainer(BoundType? type) =>
            type is not null
            && HirReader.BuiltInBaseName(type, _analysis) is "List" or "Option" or "Map" or "Set" or "Result";

        private readonly HashSet<LetStatement> _typeless = new(ByReference.Instance);

        private readonly HashSet<LetStatement> _unpinnedHolders = new(ByReference.Instance);

        private readonly HashSet<AstNode> _untyped = new(ByReference.Instance);

        private bool Untyped(AstNode node, BoundType? type) => _typeless.Count > 0 && _typed.SymbolOf(node) switch
        {
            Symbol.Let { Statement: var let } when node is IdentifierExpr => _typeless.Contains(let),
            Symbol.LambdaParam { Lambda: var lambda } when node is IdentifierExpr => _untyped.Contains(lambda),
            Symbol.ArmBinder { Binder: var binder } when node is IdentifierExpr => _untyped.Contains(binder),
            _ => (type is null || UnfinishedWithin(type))
                && (AstWalk.Children(node).Any(_untyped.Contains)
                    || node is CallExpr { Target: MemberAccessExpr { Object: var receiver } } && _untyped.Contains(receiver)),
        };

        public bool ReadRefusedLets(AstNode root)
        {
            if (_typeless.Count == 0) return false;
            var found = false;
            // A `let` over the name (`let c = q`) reads the holder too.
            LetStatement? Holder(AstNode name) => _typed.SymbolOf(name) is Symbol.Let { Statement: var let }
                ? _typeless.Contains(let) && HoldsARefusedConstruction(let.Value) ? let
                : let.Value is IdentifierExpr inner ? Holder(inner) : null
                : null;
            void Visit(AstNode node)
            {
                if (node is IdentifierExpr && Holder(node) is { } let
                    && _expectedAt.TryGetValue(node, out var slot) && !Unfinished(slot))
                    found |= typer._readRefused.Add(let);
                foreach (var child in AstWalk.Children(node)) Visit(child);
            }
            Visit(root);
            return found;
        }

        private bool ReadsARetypedLet(AstNode node) =>
            node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.Let { Statement: var let }
                && sites.Lets.ContainsKey((let.Location, let.Name))
            || AstWalk.Children(node).Any(ReadsARetypedLet);

        private void Statement(AstNode node, ref ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            switch (node)
            {
                case Block block:
                {
                    var inner = env;
                    for (var i = 0; i < block.Statements.Count; i++)
                    {
                        Statement(block.Statements[i], ref inner, null);
                        if (block.Statements[i] is LetStatement let)
                            ScopeLet(let, i + 1 < block.Statements.Count ? block.Statements[i + 1] : block.TrailingExpr);
                    }
                    if (block.TrailingExpr is not null)
                        Value(block.TrailingExpr, inner, expected);
                    return;
                }
                case LetStatement let:
                {
                    var written = ReferenceEquals(let, typer._unannotated) ? null : let.TypeAnnotation;
                    var annotation = written is null ? null : _analysis.BindType(written);
                    if (written is not null)
                    {
                        _typed.RecordType(written, annotation);
                        if (annotation is null)
                            Hole(written, $"the type `{written.Name}` names nothing here");
                    }
                    var pin = annotation is null && pins.TryGetValue(let, out var pinned) ? pinned : null;
                    if (pin is not null) _typed.RecordPin(let, pin);
                    if (pin is not null) { Inherit(let.Value); _pinnedValues++; }
                    if (pin is not null && HoldsARefusedConstruction(let.Value)) _peerSlot[let.Value] = null;
                    _letValues.Add(Unwrap(let.Value));
                    BoundType? value;
                    try { value = Value(let.Value, env, annotation ?? pin); }
                    finally { if (pin is not null) _pinnedValues--; }
                    _typed.RecordType(let, annotation ?? value ?? pin);
                    if (annotation is null && pin is null
                        && (value is null || Unfinished(value)
                            || let.Value is ConstructExpr refusedMap && _ownJoinRefusals.Contains(refusedMap) && UnfinishedWithin(value))
                        && let.Value is not ConstructExpr { Bare: true } && !_untyped.Contains(let.Value))
                        _unfinishedLets.Add(let);
                    else if (annotation is null && pin is null && value is not null
                        && ReadMerges(let.Value).Any(merge => merge is not ListExpr
                            || merge is ListExpr { Elements.Count: > 1 } && UnfinishedWithin(value))
                        && HoldsARefusedConstruction(let.Value))
                        _readMerges.Add(let);
                    env = env.SetItem(let.Name, new Symbol.Let(let.Name, let));
                    return;
                }
                case ReturnStatement ret:
                    Value(ret.Value, env, returnSlot);
                    return;
                case RejectStatement reject:
                {
                    if (ResultFlow.Branches(reject.Error) && typer._root is { } root
                        && typer._bodies.TryGetValue(root, out var function)
                        && ExternContracts.GetEffectiveRejects(function) is not null)
                        typer.BranchingRejection(reject.Error, function);
                    var namesAliasRejection = typer.NamesAliasRejection(reject.Error);
                    if (namesAliasRejection)
                        typer.Target(reject.Error);
                    if (RejectionForms.ResolveNamed(reject.Error) is not null)
                        for (AstNode? head = reject.Error; head is not null; head = (head as CallExpr)?.Target)
                            _typed.RecordRejectionHead(head.Location);
                    var readsValue = reject.Error is IdentifierExpr valueName
                        && TransitionRejections.IsValue(env.GetValueOrDefault(valueName.Name), valueName.Name)
                        || ReadsAField(reject.Error, env);
                    Value(reject.Error, env, readsValue ? null : typer.RejectSlot(reject.Error));
                    if (namesAliasRejection && _typed.TypeOf(reject.Error) is null)
                        OpaqueRejectionHead(reject.Error);
                    return;
                }
                case EmitStatement emit:
                    Value(emit.Event, env, null);
                    return;
                case ExprStatement statement:
                    Value(statement.Expression, env, expected);
                    return;
                case IfStatement conditional:
                {
                    Value(conditional.Condition, env, Condition(conditional.Condition, "an `if` condition"));
                    var then = env;
                    Statement(conditional.ThenBlock, ref then, null);
                    if (conditional.ElseBlock is not null)
                    {
                        var otherwise = env;
                        Statement(conditional.ElseBlock, ref otherwise, null);
                    }
                    return;
                }
                default:
                    Value(node, env, expected);
                    return;
            }
        }

        private BoundType? Value(AstNode node, ImmutableDictionary<string, Symbol> env, BoundType? expected,
            BoundType? constructedAlias = null, bool receiver = false)
        {
            if (node is Block or LetStatement or ReturnStatement or RejectStatement or EmitStatement
                or IfStatement or ExprStatement)
            {
                var inner = env;
                Statement(node, ref inner, expected);
                return node is Block { TrailingExpr: { } trailing } ? _typed.TypeOf(trailing) : null;
            }
            if (node is BinaryExpr { Left: BinaryExpr, Operator: not ("==" or "!=") } binaryChain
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
            if (node is IfExpr or MatchExpr or TableExpr)
                _typed.ForgetJoin(node);
            if (typer._rowSlots.Contains(node))
                foreach (var part in node switch
                         {
                             SomeExpr some => [some.Value],
                             ListExpr list => list.Elements,
                             _ => (IEnumerable<AstNode>)[],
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
            if (node is ListExpr) _typed.RecordListSlot(node, expected is not null);
            try
            {
                var named = true;
                Symbol.Variant? caseOverMember = null;
                if (node is ItExpr && SubjectApplications.AppliedFunction(node, rowOwner) is { } applied)
                    _typed.RecordSymbol(node, new Symbol.Declaration(typer._module.Name, applied.Name));
                if (node is IdentifierExpr or QualifiedIdentifierExpr)
                {
                    if (typer.Resolve(node, env, _current, expected) is { } symbol)
                    {
                        _typed.RecordSymbol(node, symbol);
                        if (node is IdentifierExpr { Name: var read } && symbol is Symbol.Variant readCase
                            && env.TryGetValue(read, out var member) && member is Symbol.Field)
                            caseOverMember = readCase;
                        if (node is IdentifierExpr { Name: var spelled }
                            && typer.SubjectMemberReading(spelled, symbol, expected) is { Variant: { } both, Fits: true })
                            Hole(node,
                                $"`{spelled}` has two readings here: the member `{spelled}` of the result, and the case "
                                + $"`{both.Owner.Name.Head}.{spelled}`; write `{both.Owner.Name.Head}.{spelled}` for the case",
                                DiagnosticCodes.SubjectMemberOrVariant);
                        if (node is QualifiedIdentifierExpr path && symbol is Symbol.Member)
                        {
                            PathPrefixes(path, env);
                            if (env.TryGetValue(path.Parts[0], out var head))
                                _typed.RecordPathHead(path, head);
                        }
                    }
                    else
                        named = false;
                }
                BoundType? type;
                if (node is ConstructExpr { Bare: true, Type.Name.Length: 0 } bare)
                    type = BareConstruct(bare, env, expected);
                else if (node is ConstructExpr open && OpenGeneric(open) is { } generic)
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
                else if (node is ConstructExpr brace && GenericBraceVariant(brace, expected) is { } braceVariant)
                    type = InstantiatedBraceVariant(brace, braceVariant, env, expected);
                else if (node is ConstructExpr map && OpenMap(map))
                    type = InferredMap(map, env, expected);
                else
                {
                    if (_inherited.Contains(node) && _typed.RecordedTypeOf(node) is { } earlier && MentionsAParameter(earlier))
                        _typed.ForgetTransient(node);
                    type = node is ConstructExpr ? Synthesize(node, expected) : null;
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
                    if (type is null && node is QualifiedIdentifierExpr guardedPath
                        && typer.ReadsThroughAGuard(guardedPath)
                        && _typed.SymbolOf(guardedPath) is Symbol.Member guardedMember)
                        type = SymbolType(guardedMember, node);
                    if (node is CallExpr call && type is not null && GenericVariant(call) is { Owner.TypeArguments.Count: 0 } inferred)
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
            BinaryExpr root, ImmutableDictionary<string, Symbol> env, BoundType? expected,
            BoundType? constructedAlias, bool receiver)
        {
            var savedRootOuter = _current;
            var frames = new Stack<(BinaryExpr Node, BoundType? Expected, BoundType? ConstructedAlias, bool Receiver,
                BoundType? ConditionSlot, BoundSite? Outer, bool Logical, bool Comparison, bool RightTakes)>();
            try
            {
                AstNode current = root;
                var curExpected = expected;
                var curConstructedAlias = constructedAlias;
                var curReceiver = receiver;
                while (current is BinaryExpr bin && bin.Left is BinaryExpr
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

                    typer._rowSlots.Add(bin.Left);
                    typer._rowSlots.Add(bin.Right);
                    typer._wantsPayload.Add(bin.Left);
                    typer._wantsPayload.Add(bin.Right);
                    _typed.RecordOperand(bin.Left);
                    _typed.RecordOperand(bin.Right);

                    var logical = bin.Operator is "&&" or "||";
                    var comparison = !logical && bin.Operator is "<" or "<=" or ">" or ">=";
                    if (comparison)
                        KeepsOptionBeside(bin.Left, bin.Right);
                    var rightTakes = !logical && (HoleShaped(bin.Right)
                        || comparison && LiteralShaped(bin.Right) && LiteralShapes.AsNumericLiteral(bin.Right) is null
                            && !WholeNumberConstants.TryLiteral(bin.Right, out _));

                    frames.Push((bin, curExpected, curConstructedAlias, curReceiver, conditionSlot, outer, logical, comparison, rightTakes));
                    current = bin.Left;
                    curExpected = logical ? Condition(bin.Left, $"an operand of `{bin.Operator}`") : null;
                    curConstructedAlias = null;
                    curReceiver = false;
                }

                var left = Value(current, env, curExpected, curConstructedAlias, curReceiver);
                while (frames.Count > 0)
                {
                    var (bin, bExpected, bConstructedAlias, bReceiver, bConditionSlot, bOuter, logical, comparison, rightTakes) = frames.Pop();
                    var rightExpected = logical
                        ? Condition(bin.Right, $"an operand of `{bin.Operator}`")
                        : rightTakes ? left : null;
                    Value(bin.Right, env, rightExpected);
                    if (comparison && SubjectPathOf(bin.Left, env) is { } path
                        && string.Equals(path, SubjectPathOf(bin.Right, env), StringComparison.Ordinal))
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
            AstNode node, ImmutableDictionary<string, Symbol> env, BoundType? expected,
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
            if (type is not null && expected is null && node is SomeExpr or ListExpr && HoldsAnOwnJoinRefusal(node))
                type = null;
            if (node switch
                {
                    ListExpr list => list.Elements,
                    ConstructExpr entries when OpenMap(entries) => entries.Assignments.Select(entry => entry.Value).ToList(),
                    _ => null,
                } is { } elements && elements.Any(element => _typed.HasSiblingRefusalBelow(element, _analysis)))
                UnpinnedNotesWithin(elements);
            if (expected is not null && _typed.LetReadBy(node) is { } pinnedMap && _ownJoinRefusals.Contains(pinnedMap.Value))
                type = _typed.TypeOf(pinnedMap);
            if (_typed.LetReadBy(node) is { } binding && _typed.TypeOf(binding) is null
                && _typed.HasSiblingRefusalBelow(binding.Value, _analysis))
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
            if (node is QualifiedIdentifierExpr casePath && _typed.SymbolOf(casePath) is Symbol.Member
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
                _untyped.Add(node);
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
                             !ReferenceEquals(result.Node, node) && !FitsSlot(result.Type, result.Slot)))
                    type = null;
            }
            _typed.RecordType(node, type);
            if (_typed.SymbolOf(node) is Symbol.Variant variant && !_callTargets.Contains(node)
                && !typer._expectedRejections.Contains(node) && !typer._variantTests.Contains(node)
                && PayloadOf(variant) is { } fields)
                PayloadHole(node, fields);
            if (!named)
                Hole(node, typer._rejectionTargets.Contains(node) || typer.UnboundHeadArgument(node)
                    ? null
                    : $"`{TrulicExpressionFormatter.Format(node)}` names nothing here");
            else if ((type is null || _mapJoins.Contains(node)) && _unpinnedVariants.TryGetValue(node, out var unpinned))
            {
                if (!typer._unpinnedRowValues.Contains(node))
                    Hole(node, typer._rejectionTargets.Contains(node) && !typer._unclosedHeads.Contains(node)
                        || typer._unpinnedRowValues.Contains(typer._root!) || _followers.Contains(node)
                        || _untyped.Contains(node) ? null : unpinned);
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
                if (foreign || _twoReadings.Contains(node) || _untyped.Contains(node) || Follows(node) && !_ownJoinRefusals.Contains(node) || typer._rejectionTargets.Contains(node)
                    || typer._undefinedSlots.Contains(node) || ReadsAnUnimportedField(node)
                    || typer.UntypedBindingUse(node) || ReadsAnOldSpelling(node))
                    Hole(node, null);
                else if (NamesAType(node))
                    Hole(node, $"`{TrulicExpressionFormatter.Format(node)}` names a type, not a value");
                else if (node is IfExpr)
                    Hole(node, "the branches of this `if` share no type", branchJoin: true);
                else if (node is MatchExpr)
                    Hole(node, "the arms of this `match` share no type", branchJoin: true);
                else if (node is TableExpr)
                    Hole(node, "the rows of this `table` share no type", branchJoin: true);
                else
                    Hole(node, $"the type of `{TrulicExpressionFormatter.Format(node)}` cannot be inferred here"
                        + (expected is null && node is ConstructExpr { Type.TypeArgs.Count: 0 } brace
                            && !brace.Type.Name.Contains('.') ? HiddenCaseOwnerHint(brace) : null));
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
            if (node is BinaryExpr binary)
                OperandReads(binary);
            if (typer._equalityComparisons.Contains(node) && Results([node], node) is not null)
                RetractDeclarationHolesHeldBy(node);
            return type;
        }

        private HashSet<AstNode>? _conditionResults;

        private BoundType? ConditionResultSlot(AstNode node, bool branching, BoundType? expected)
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

        private void MarkConditionResults(AstNode node)
        {
            if (!(_conditionResults ??= new(ByReference.Instance)).Add(node)
                || ResultFlow.ResultChildren(node) is not { } results)
                return;
            foreach (var result in results)
                MarkConditionResults(result);
        }

        private bool ResultsFitSlot(AstNode branch, BoundType slot, bool receiver)
        {
            foreach (var leaf in ResultFlow.Leaves(branch))
                if (!FitsSlot(_typed.TypeOf(leaf), slot) && !(receiver && ReceiverListFitsSlot(leaf, slot)))
                    return false;
            return true;
        }

        private bool ReceiverListFitsSlot(AstNode node, BoundType slot) =>
            slot.Identity is BoundTypeIdentity.BuiltIn { Name: "List" }
            && ListBuilders.Leaves(node).Any()
            && _typed.ResultsAt(node, slot, _analysis, expandListBuilders: true)
                .All(result => FitsSlot(result.Type, result.Slot));

        private bool FitsSlot(BoundType? type, BoundType slot) =>
            type is not null && ConversionLattice.Between(type, slot, _analysis) is not null;
        private void KeepsOptionBeside(AstNode left, AstNode right)
        {
            foreach (var (read, other) in new[] { (left, right), (right, left) })
            {
                if (!typer._present.Contains(read)) continue;
                if (other is NoneExpr or LiteralExpr { Kind: LiteralKind.None } or SomeExpr
                    || !typer._present.Contains(other)
                       && Peek(other) is { } otherType && OwnOptionPayload(otherType) is not null)
                    typer._keepsOption.Add(read);
            }
        }

        private static IEnumerable<AstNode> WithinReceiver(AstNode node) =>
            AstWalk.Children(node).SelectMany(WithinReceiver).Prepend(node);

        private BoundType? Peek(AstNode node) =>
            _current is { } site
                ? typer.Reader.Synthesize(node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                : null;

        private BoundType? Narrowed(AstNode node, BoundType? type, BoundType? expected)
        {
            if (node is not (IdentifierExpr or QualifiedIdentifierExpr or MemberAccessExpr)
                || type is null
                || !typer._present.Contains(node)
                || typer._keepsOption.Contains(node)
                || OwnOptionPayload(type) is not { } payload)
                return null;
            var wanted = expected is null
                ? typer._wantsPayload.Contains(node)
                : _analysis.ResolveBaseType(expected)?.Base is not { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" } };
            return wanted ? _analysis.Relocate(payload, node.Location) : null;
        }

        private BoundType? OptionSource(AstNode node, BoundType? type) =>
            type is not null && OwnOptionPayload(type) is null
                && typer._narrowedFrom.TryGetValue(node, out var source) ? source : type;

        private BoundType? OwnOptionPayload(BoundType type) =>
            _analysis.ResolveBaseType(type) is
                { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } }
                ? payload
                : null;

        private void OperandReads(BinaryExpr binary)
        {
            if (binary.Operator is "==" or "!=" or "&&" or "||") return;
            var ordering = binary.Operator is "<" or "<=" or ">" or ">=";
            foreach (var (operand, other) in new[] { (binary.Left, binary.Right), (binary.Right, binary.Left) })
            {
                if (_typed.TypeOf(operand) is not { } type
                    || _typed.SlotAt(operand) is not null
                    || _analysis.ResolveBaseType(type) is not
                        { AliasHops: > 0, Base: { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 } scalar })
                    continue;
                if (ordering && _typed.TypeOf(other) is { } otherType && ModuleAnalysis.SameType(type, otherType))
                    continue;
                if (ConversionLattice.Between(type, scalar, _analysis) is { } read)
                    _typed.RecordConversion(operand, read, scalar);
            }
        }

        private (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner)? OpenGeneric(
            ConstructExpr construct)
        {
            if (construct.Type.TypeArgs.Count > 0
                || construct.Assignments.Count > 0 && construct.Assignments[0].IsMapEntry
                || _analysis.ConstructType(construct.Type) is not { } owner
                || _analysis.DeclarationOf(owner) is not { Arity: > 0 } declaration)
            {
                return null;
            }
            return declaration.Declaration switch
            {
                ShapeDecl shape => (declaration.Module.Name, shape.Name, shape.TypeParams, owner),
                EntityDecl entity => (declaration.Module.Name, entity.Name, entity.TypeParams, owner),
                _ => null,
            };
        }

        private BoundType? BareConstruct(ConstructExpr construct, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            if (expected is not null && _analysis.DeclarationOf(expected) is { Declaration: ShapeDecl or EntityDecl })
            {
                var built = _analysis.Relocate(expected, construct.Location);
                Children(construct, env, built, expected);
                return built;
            }
            Children(construct, env, null, expected);
            var written = construct.Assignments.Where(assignment => assignment.Path.Count > 0)
                .Select(assignment => assignment.Path[0]).Distinct(StringComparer.Ordinal).ToList();
            if (expected is not null && _analysis.DeclarationOf(expected) is { Declaration: UnionDecl union }
                && _analysis.VariantDomainOf(expected, typer.InjectionScope) is { } domain)
            {
                var cases = domain.EffectiveVariants
                    .Where(variant => written.All(field => variant.Fields.Any(declared => declared.Name == field)))
                    .Select(variant => variant.Name).ToList();
                _unpinnedVariants[construct] =
                    $"`{{ … }}` at a slot of the union `{union.Name}` must name its case: write "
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
            ConstructExpr construct,
            (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner) generic,
            ImmutableDictionary<string, Symbol> env,
            BoundType? expected)
        {
            var start = _holes.Count;
            var fields = _analysis.ConstructFields(construct.Type);
            foreach (var value in ParameterisedFields(construct.Assignments, fields)) { Inherit(value); _givenByPeers.Add(value); }
            Children(construct, env, null, expected);
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            var refused = false;
            var asControl = JoinsAsItsControl(construct, start, assignment => assignment.Path.Count == 1
                && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field ? _analysis.BindType(field.Type) : null);
            foreach (var assignment in construct.Assignments)
            {
                if (assignment.Path.Count == 1
                    && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } fieldType
                    && FieldEvidence(assignment.Value, fieldType, asControl, shape: true) is { } value
                    && !BindEvidence(fieldType, value, generic.Module, generic.Name, bindings, assignment.Value))
                    refused = true;
            }
            if (refused)
            {
                typer._contextFreeMerges.Add(construct);
                var partial = AgreeingInstance(generic.Owner, generic.Module, generic.Name, generic.Parameters, bindings);
                _typed.RecordRefusedInstance(construct, partial,
                    _analysis.Relocate(FirstEvidenceInstance(partial, generic.Parameters, bindings), construct.Location));
                bool Agrees(FieldAssignment assignment) => assignment.Path.Count == 1
                    && fields?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared)
                    && _analysis.MemberTypeOf(partial, assignment.Path[0]) is { } slot && !MentionsTypeParameter(slot);
                RefusedConstructions[construct] = [.. ParameterisedFields(construct.Assignments.Where(assignment => !Agrees(assignment)), fields)];
                RetractHolesWithin(start, construct.Assignments.Where(Agrees).Select(assignment => assignment.Value).ToList());
                Construct(construct, env, partial, Agrees);
                return null;
            }
            var siblingRefusal = construct.Assignments.Any(assignment => _typed.HasSiblingRefusalBelow(assignment.Value, _analysis));
            foreach (var parameter in bindings.Where(binding => siblingRefusal ? MentionsAParameter(binding.Value[0]) : UnfinishedWithin(binding.Value[0]))
                         .Select(binding => binding.Key).ToList())
                bindings.Remove(parameter);
            var declaredFields = _analysis.DeclarationOf(generic.Owner)?.Declaration switch
            {
                ShapeDecl shape => shape.Fields,
                EntityDecl entity => entity.Fields,
                _ => null,
            };
            string Unpinned() =>
                $"cannot infer {string.Join(" and ", Unfollowed(construct, declaredFields, [.. generic.Parameters.Where(parameter => !bindings.ContainsKey(parameter))]).Select(parameter => $"`{parameter}`"))} of `{generic.Name}` "
                + $"for `{construct.Type.Name} {{ … }}`: nothing here pins it. "
                + $"Write `{construct.Type.Name}<{string.Join(", ", generic.Parameters.Select(_ => "…"))}> {{ … }}`, "
                + "or use the value where a slot states its type";
            if (!generic.Parameters.All(bindings.ContainsKey) && siblingRefusal)
            {
                UnpinnedNotesFollow(start);
                if (asControl && InstanceAsBefore(construct, fields, generic) is { } before) _instancesAsBefore[construct] = before;
                UnpinnedAsItsControl(construct, start, asControl, Unpinned);
                return null;
            }
            var besideJoins = !generic.Parameters.All(bindings.ContainsKey)
                && construct.Assignments.Any(assignment => JoinFailsBelow(assignment.Value));
            for (var i = _holes.Count - 1; i >= start; i--)
            {
                if (besideJoins && _slotRefusals.Contains(_holes[i].Node)) continue;
                _followers.Add(_holes[i].Node);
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

        internal static bool OpenMap(ConstructExpr construct) =>
            construct.Type is { Name: "Map", TypeArgs.Count: 0 }
            && construct.Assignments.All(assignment => assignment.IsMapEntry);

        private BoundType? InferredMap(ConstructExpr map, ImmutableDictionary<string, Symbol> env, BoundType? expected)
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
            var keys = map.Assignments.Select(assignment => (AstNode)assignment.Key!).ToList();
            var values = map.Assignments.Select(assignment => assignment.Value).ToList();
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

        private List<string> Unfollowed(ConstructExpr construct, IReadOnlyList<FieldDecl>? declared, List<string> missing)
        {
            var rest = missing.Where(parameter => !construct.Assignments.Any(assignment => assignment.Path.Count == 1
                && (_untyped.Contains(assignment.Value)
                    || assignment.Value is IdentifierExpr && _typed.SymbolOf(assignment.Value) is Symbol.Let { Statement: var holder }
                       && _unpinnedHolders.Contains(holder))
                && declared?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                && Names(field.Type, parameter))).ToList();
            if (rest.Count > 0) return rest;
            _untyped.Add(construct);
            return missing;
        }

        private static bool Names(TypeRef type, string parameter) =>
            type.Name == parameter || type.TypeArgs.Any(argument => Names(argument, parameter));

        internal static bool MentionsAParameter(BoundType type) =>
            type.Identity is BoundTypeIdentity.TypeParameter || type.TypeArguments.Any(MentionsAParameter);

        private Symbol.Variant? GenericBraceVariant(ConstructExpr construct, BoundType? expected)
        {
            if (construct.Type.TypeArgs.Count > 0
                || construct.Assignments.Any(assignment => assignment.IsMapEntry)
                || _analysis.ConstructType(construct.Type) is not null)
                return null;
            var variant = construct.Type.Name.Contains('.')
                ? ConstructedVariant(construct, expected) is { } owner
                    ? new Symbol.Variant(owner, construct.Type.Name.Split('.')[^1])
                    : null
                : typer.VariantOf(construct.Type.Name, expected) as Symbol.Variant;
            return variant is not null && _analysis.GenericUnionOf(variant.Owner) is not null ? variant : null;
        }

        private BoundType? InstantiatedBraceVariant(
            ConstructExpr construct, Symbol.Variant variant, ImmutableDictionary<string, Symbol> env, BoundType? expected)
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
                    if (assignment.Path.Count == 1
                        && payload?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                        && _analysis.BindType(field.Type) is { } fieldType
                        && FieldEvidence(assignment.Value, fieldType, asControl) is { } value
                        && !BindEvidence(fieldType, value, module, union, bindings, assignment.Value))
                        refused = true;
                if (refused)
                {
                    typer._contextFreeMerges.Add(construct);
                    var partial = AgreeingInstance(owner, module, union, parameters, bindings);
                    _typed.RecordRefusedInstance(construct, partial,
                        _analysis.Relocate(FirstEvidenceInstance(partial, parameters, bindings), construct.Location));
                    bool Agrees(FieldAssignment assignment) => assignment.Path.Count == 1
                        && payload?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                        && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared)
                        && !MentionsTypeParameter(_analysis.Instantiated(declared, partial));
                    RefusedConstructions[construct] = [.. ParameterisedFields(construct.Assignments.Where(assignment => !Agrees(assignment)), payload)];
                    RetractHolesWithin(start, construct.Assignments.Where(Agrees).Select(assignment => assignment.Value).ToList());
                    BraceVariantFields(construct, variant, env, payload, partial, Agrees);
                    return null;
                }
                foreach (var parameter in bindings.Where(binding => MentionsAParameter(binding.Value[0])).Select(binding => binding.Key).ToList())
                    bindings.Remove(parameter);
                // As for a construction: a field's sibling refusal stands alone.
                if (!parameters.All(bindings.ContainsKey)
                    && construct.Assignments.Any(assignment => _typed.HasSiblingRefusalBelow(assignment.Value, _analysis)))
                {
                    UnpinnedNotesFollow(start);
                    UnpinnedAsItsControl(construct, start, asControl, Unpinned);
                    _typed.RecordType(construct.Type, null);
                    return null;
                }
                for (var i = start; i < _holes.Count; i++)
                    _followers.Add(_holes[i].Node);
                Retract(start, _holes.Count);
                if (!parameters.All(bindings.ContainsKey))
                {
                    UninferredConstructions[construct] = [.. ParameterisedFields(construct.Assignments, payload)];
                    _unpinnedVariants[construct] = Unpinned();
                    _typed.RecordType(construct.Type, null);
                    return null;
                }
                string Unpinned() =>
                    $"cannot infer {string.Join(" and ", Unfollowed(construct, payload, [.. parameters.Where(parameter => !bindings.ContainsKey(parameter))]).Select(parameter => $"`{parameter}`"))} of `{union}` "
                    + $"for `{construct.Type.Name} {{ … }}`: nothing here pins it. "
                    + "Use the value where a slot states its type, "
                    + $"such as a `let` written `: {union}<{string.Join(", ", parameters.Select(_ => "…"))}>`";
                instance = owner with { TypeArguments = [.. parameters.Select(parameter => bindings[parameter][0])] };
            }
            instance = _analysis.Relocate(instance, construct.Location);
            BraceVariantFields(construct, variant, env, payload, instance);
            return instance;
        }

        private void BraceVariantFields(
            ConstructExpr construct, Symbol.Variant variant, ImmutableDictionary<string, Symbol> env,
            IReadOnlyList<FieldDecl>? payload, BoundType? instance,
            Func<FieldAssignment, bool>? only = null)
        {
            if (only is null) _typed.RecordType(construct.Type, instance);
            var variantName = $"{(instance ?? variant.Owner).Name.Head}.{variant.Name}";
            foreach (var assignment in construct.Assignments.Where(only ?? (_ => true)))
            {
                var field = assignment.Path.Count == 1
                    ? payload?.FirstOrDefault(declared => declared.Name == assignment.Path[0])
                    : null;
                var declared = field is null ? null : _analysis.BindType(field.Type);
                var slot = instance is null || declared is null ? declared : _analysis.Instantiated(declared, instance);
                if (slot is not null && MentionsTypeParameter(slot)) slot = null;
                if (slot is not null) _payloadSlots[assignment.Value] = $"payload field '{field!.Name}' of variant '{variantName}'";
                Value(assignment.Value, env, slot);
            }
        }

        private void RecheckPayload(CallExpr call, Symbol.Variant variant, BoundType instance, ImmutableDictionary<string, Symbol> env)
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

        private Symbol.Variant? GenericVariant(AstNode node) =>
            (node switch
            {
                IdentifierExpr or QualifiedIdentifierExpr => _typed.SymbolOf(node),
                CallExpr { Target: (IdentifierExpr or QualifiedIdentifierExpr) and var target } => _typed.SymbolOf(target),
                _ => null,
            }) is Symbol.Variant variant && _analysis.GenericUnionOf(variant.Owner) is not null
                ? variant
                : null;

        private BoundType? InstantiatedVariant(AstNode node, Symbol.Variant variant, BoundType? expected)
        {
            var (module, union, parameters) = _analysis.GenericUnionOf(variant.Owner)!.Value;
            var owner = _analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner;
            if (owner.TypeArguments.Count == parameters.Count)
                return _analysis.Relocate(owner, node.Location);
            if (expected is not null && _analysis.ResolveBaseType(expected)?.Base is { } slot
                && slot.Identity == owner.Identity && slot.TypeArguments.Count == parameters.Count)
                return _analysis.Relocate(slot, node.Location);
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            if (node is CallExpr call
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
            if (node is CallExpr { Arguments: var given } && given.Any(argument => _typed.HasSiblingRefusalBelow(argument, _analysis)))
                return null;
            var missing = parameters.Where(parameter => !bindings.ContainsKey(parameter)).ToList();
            var written = TrulicExpressionFormatter.Format(node is CallExpr { Target: var target } ? target : node);
            _unpinnedVariants[node] =
                $"cannot infer {string.Join(" and ", missing.Select(parameter => $"`{parameter}`"))} of `{union}` for `{written}`: "
                + $"nothing here pins it. Write `{union}<{string.Join(", ", parameters.Select(_ => "…"))}>.{variant.Name}`, "
                + "or use the value where a slot states its type";
            return null;
        }

        private BoundType? Synthesize(AstNode node, BoundType? expected)
        {
            if (node is CallExpr pinned && _genericRowInstances.TryGetValue(pinned, out var rowInstance))
                return _analysis.Relocate(rowInstance, pinned.Location);
            if (node is CallExpr head && typer._transitionHeads.TryGetValue(head, out var transition))
                // A generic host is the instantiation its subject spells.
                return head.Arguments.Count > 0 && _typed.TypeOf(head.Arguments[0]) is { TypeArguments.Count: > 0 } instance
                       && transition.Owner is { } host && SameDeclaration(instance, host)
                    ? _analysis.Relocate(instance, head.Location)
                    : transition.Owner;
            if (node is CallExpr fold && _foldAccumulators.TryGetValue(fold, out var accumulator))
                return accumulator;
            if (node is CallExpr map && _mappedLists.TryGetValue(map, out var mapped))
            {
                if (map.Arguments.OfType<LambdaExpr>().FirstOrDefault() is not { } mapper
                    || _typed.TypeOf(mapper.Body) is not { } produced
                    || mapped.TypeArguments is not [var element]
                    || _analysis.ValueFitsSlot(produced, element)
                    || LiteralShaped(mapper.Body))
                    return mapped;
                RecordMappedResults(mapper.Body);
                return _analysis.BuiltInType("List", [produced], map.Location);
            }
            if (SubjectApplications.AppliedFunction(node, rowOwner) is { } subject
                && !(node is CallExpr { Target: var applied } && _typed.SubjectReadByName(applied) is not null))
                return _analysis.BindType(subject.ReturnType);
            if (node is LambdaExpr lambda)
                return _typed.TryGetLambdaParameter(lambda, out var parameter) && parameter is not null
                       && _typed.TypeOf(lambda.Body) is { } body
                    ? _analysis.BuiltInType("Func", [parameter, body], lambda.Location)
                    : null;
            if (node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.LambdaParam { Lambda: var lambdaOf }
                && _typed.TryGetLambdaParameter(lambdaOf, out var parameterType) && parameterType is not null)
                return parameterType;
            if (LiteralShapes.AsNumericLiteral(node) is { } number && expected is not null
                && _analysis.ResolveBaseType(expected)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var numeric } } numericType
                && HirReader.LiteralSpellsBase(number, numeric))
                return _analysis.Relocate(numericType, node.Location);
            // A text literal at a slot whose base is a scalar it spells is that scalar; an alias of the scalar is
            // entered by the conversion at the slot.
            if (node is LiteralExpr { Kind: LiteralKind.String } text && expected is not null
                && _analysis.ResolveBaseType(expected) is { Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var scalar } } scalarType } resolvedText
                && HirReader.LiteralSpellsBase(text, scalar)
                && ScalarLiteralTextRules.Check(scalar, text.RawValue, "", text.Location) is null)
                return resolvedText.AliasHops == 0 ? expected : _analysis.Relocate(scalarType, node.Location);
            // A list literal at a `Bytes` slot is the byte string it builds.
            if (node is ListExpr && expected is not null && IsBuiltIn(expected, "Bytes"))
                return expected;
            if (GenericVariant(node) is { } generic)
                return InstantiatedVariant(node, generic, expected);
            if (node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } colorColor }
                && _current is { } callSite && SiteIndex.ScopeTypeOf(callSite, colorColor.Parts[0]) is { } headType
                && ColorColorCalls.TwoReadings(colorColor, headType, _analysis) != ColorColorCalls.StaticMember.None)
            {
                _twoReadings.Add(node);
                return null;
            }
            if (InstantiatedBinding(node) is { } instantiated)
                return instantiated;
            if (node is CallExpr { Target: IdentifierExpr built } && typer._targetCalls.ContainsKey(built)
                && _typed.SymbolOf(built) is Symbol.Variant state)
                return _analysis.Relocate(state.Owner, node.Location);
            if (node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.ArmBinder { Binder: var armBinder }
                && _typed.TypeOf(armBinder) is { } armType)
                return armType;
            if ((node is TableExpr || node is MatchExpr or IfExpr && !Statements(node)) && expected is null
                && JoinTypeOf(ResultFlow.Leaves(node)) is not null)
                return ResultJoin(node);
            if (_current is { } site
                && typer.Reader.Synthesize(
                    node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders) is { } bound)
                return bound;
            if (_current is null
                && typer.Reader.Synthesize(
                    node, new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis) is { } rootless)
                return rootless;
            return node switch
            {
                NoneExpr when expected is not null && IsBuiltIn(expected, "Option") => expected,
                ListExpr { Elements.Count: 0 } when expected is not null && IsBuiltIn(expected, "List") => expected,
                SomeExpr some when _typed.TypeOf(some.Value) is { } payload =>
                    _analysis.BuiltInType("Option", [payload], some.Location),
                SomeExpr when expected is not null && IsBuiltIn(expected, "Option") => expected,
                ListExpr list when ElementJoin(list) is { } element =>
                    _analysis.BuiltInType("List", [element], list.Location),
                ListExpr when expected is not null && IsBuiltIn(expected, "List") => expected,
                ConstructExpr construct when expected is not null
                    && SameDeclaration(_analysis.ConstructType(construct.Type), expected) => expected,
                ConstructExpr { Type.Name: "_Init" } when expected is not null => expected,
                ConstructExpr construct => _analysis.ConstructType(construct.Type) ?? ConstructedVariant(construct, expected),
                IdentifierExpr id when rootNames is not null && rootNames.TryGetValue(id.Name, out var named)
                    && _typed.SymbolOf(id) is Symbol.Parameter => named,
                QualifiedIdentifierExpr or CallExpr { Target: QualifiedIdentifierExpr }
                    when _typed.SymbolOf(node is CallExpr { Target: var target } ? target : node) is Symbol.BuiltIn { Name: var builtIn }
                    && builtIn.Contains('.') =>
                    typer.Reader.Synthesize(
                        node, new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis),
                IdentifierExpr or QualifiedIdentifierExpr when _typed.SymbolOf(node) is { } symbol => SymbolType(symbol, node),
                CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call
                    when _typed.SymbolOf(call.Target) is Symbol.Variant variant => _analysis.Relocate(variant.Owner, call.Location),
                CallExpr { Target: QualifiedIdentifierExpr { Parts: var path } } call
                    when _typed.SymbolOf(call.Target) is Symbol.Member { Owner: { } receiver } => MemberCall(call, receiver, path[^1]),
                CallExpr { Target: MemberAccessExpr member } call when ReceiverCallResult(call, member) is { } result => result,
                CallExpr { Target: MemberAccessExpr member } call
                    when _typed.TypeOf(member.Object) is { } receiver
                    && RejectingReceiverCall(call, receiver, member.MemberName) is { } success => success,
                CallExpr call when CalledFunction(call) is { } callee =>
                    _analysis.BindType(ExternContracts.GetEffectiveRejects(callee) is not null
                        ? ExternContracts.GetSuccessType(callee)
                        : callee.ReturnType),
                MatchExpr or IfExpr when Statements(node) => _analysis.BuiltInType("Unit", node.Location),
                FieldAssignment { Path.Count: 1 } named => _typed.TypeOf(named.Value),
                MemberAccessExpr { Object: IdentifierExpr binding } access when eventBinding is { } handled
                    && string.Equals(binding.Name, handled.Name, StringComparison.Ordinal)
                    && _typed.SymbolOf(binding) is Symbol.Parameter =>
                    EventPayloadField(handled.Union, handled.Variant, access.MemberName),
                MemberAccessExpr access when _typed.TypeOf(access.Object) is { } objectType
                    && (_analysis.MemberTypeOf(objectType, access.MemberName) ?? HirReader.AliasValue(objectType, access.MemberName, _analysis)) is { } read =>
                    read,
                MemberAccessExpr or QualifiedIdentifierExpr when _current is { } declaredSite
                    && typer.Reader.TypeNameOf(node, declaredSite.Scope, _analysis) is { } declared
                    && _analysis.BindType(TypeRef.Simple(declared, node.Location)) is { } named
                    && !HirReader.OpenContainer(named) => named,
                MatchExpr or TableExpr or IfExpr when OwnedResultType(node) is { } owned => owned,
                MatchExpr or TableExpr or IfExpr when expected is not null => expected,
                MatchExpr or TableExpr or IfExpr => ResultJoin(node),
                _ => null,
            };
        }

        private BoundType? OwnedResultType(AstNode branch)
        {
            if (typer._ownedRejectionLeaves.Count == 0)
                return null;
            foreach (var leaf in ResultFlow.Leaves(branch))
                if (typer._ownedRejectionLeaves.Contains(leaf)
                    && _typed.TypeOf(leaf) is { Identity: BoundTypeIdentity.BuiltIn { Name: "ValidationError" } } owned)
                    return _analysis.Relocate(owned, branch.Location);
            return null;
        }

        private BoundType? ReceiverCallResult(CallExpr call, MemberAccessExpr member)
        {
            if (_analysis.ReceiverCallParameterSlots(member) is not { } slots
                || slots.Count != call.Arguments.Count + 1
                || slots[0] is not { } receiverSlot
                || _typed.TypeOf(member.Object) is not { } receiver
                || _analysis.BindType(receiverSlot.Type) is not { } declared
                || ConversionLattice.Between(receiver, declared, _analysis) is null
                || _analysis.CallReturnTypeRef(new IdentifierExpr(member.MemberName, member.Location)) is not { } result)
                return null;
            return _analysis.BindType(result);
        }

        private BoundType? MemberRead(BoundType owner, string member, AstNode node)
        {
            var receiver = new IdentifierExpr("__receiver", node.Location);
            _typed.RecordTransient(receiver, owner);
            try
            {
                return typer.Reader.Synthesize(
                    new MemberAccessExpr(receiver, member, node.Location),
                    _current?.Scope ?? new Dictionary<string, string>(),
                    _current?.Types ?? new Dictionary<string, TypeRef>(),
                    _current?.BoundTypes, _analysis, _current?.Binders);
            }
            finally
            {
                _typed.ForgetTransient(receiver);
            }
        }

        private BoundType? MemberCall(CallExpr call, BoundType receiverType, string member)
        {
            var receiver = new IdentifierExpr("__receiver", call.Location);
            _typed.RecordTransient(receiver, receiverType);
            try
            {
                var reading = new CallExpr(new MemberAccessExpr(receiver, member, call.Location), call.Arguments, call.Location);
                return (_current is { } site
                    ? typer.Reader.Synthesize(reading, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                    : null) ?? RejectingReceiverCall(call, receiverType, member) ?? ConvertedReceiverCall(call, receiverType, member);
            }
            finally
            {
                _typed.ForgetTransient(receiver);
            }
        }

        /// <summary>A dotted value's receiver call whose function takes a type the value converts to, as
        /// <c>Hue.Red.Describe()</c> applies a <c>Describe(c: Color)</c>: the function's result.</summary>
        private BoundType? ConvertedReceiverCall(CallExpr call, BoundType receiverType, string member)
        {
            if (typer.ReceiverFunction(call, member) is not { } declaration
                || typer.FunctionNamed(declaration.Module, declaration.Name) is not { } callee
                || _analysis.BindType(callee.Params[0].Type) is not { } slot
                || ConversionLattice.Between(receiverType, slot, _analysis) is null)
                return null;
            return _analysis.BindType(ExternContracts.GetEffectiveRejects(callee) is not null
                    ? ExternContracts.GetSuccessType(callee)
                    : callee.ReturnType) is { } result
                ? _analysis.Relocate(result, call.Location)
                : null;
        }

        private BoundType? RejectingReceiverCall(CallExpr call, BoundType receiverType, string member)
        {
            if (typer.FunctionSymbol(member) is not { } declaration
                || typer.FunctionNamed(declaration.Module, member) is not { } callee
                || !ExternContracts.ReturnsResult(callee)
                || callee.Params.Count != call.Arguments.Count + 1
                || _analysis.BindType(callee.Params[0].Type) is not { } slot
                || ConversionLattice.Between(receiverType, slot, _analysis) is null)
                return null;
            return _analysis.BindType(ExternContracts.GetSuccessType(callee)) is { } success
                ? _analysis.Relocate(success, call.Location)
                : null;
        }

        private BoundType? ResultJoin(AstNode branch)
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

        private BoundType? HostJoin(AstNode branch) => Results(branch switch
        {
            IfExpr conditional => [conditional.ThenBranch, conditional.ElseBranch],
            MatchExpr match => match.Arms.Select(arm => arm.Body),
            TableExpr table => table.Rows.Select(row => row.Result),
            _ => [],
        }, branch);

        private Func<AstNode, BoundType?>? JoinTypeOf(IEnumerable<AstNode> results, AstNode? nested = null)
        {
            if (JoinTypes(results, _typed.TypeOf, _typed, _analysis) is not { } joined) return null;
            void Land(AstNode branch)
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

        private BoundType? Results(IEnumerable<AstNode> results, AstNode branch, Func<AstNode, BoundType?>? typeOf = null)
        {
            var types = new List<BoundType>();
            foreach (var result in results.SelectMany(ResultFlow.Results))
            {
                if (result.Node is ReturnStatement or RejectStatement) continue;
                if ((typeOf ?? _typed.TypeOf)(result.Node) is not { } type)
                    return null;
                types.Add(result.Whole(type, _analysis));
            }
            return TypesJoin(types, branch);
        }

        private BoundType? TypesJoin(List<BoundType> types, AstNode branch)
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

        private BoundType? EventPayloadField(BoundType union, string variant, string member)
        {
            var field = _analysis.VariantDomainOf(union, typer.InjectionScope)?.PayloadOf(variant)?
                .FirstOrDefault(f => string.Equals(f.Name, member, StringComparison.Ordinal));
            return field is null ? null : _analysis.BindType(field.Type);
        }

        private BoundType? ConstructedVariant(ConstructExpr construct, BoundType? expected)
        {
            if (construct.Type.Name.Contains('.'))
                return HirReader.VariantReferenceOf(
                    construct, _current?.Scope ?? new Dictionary<string, string>(), _analysis);
            return typer.VariantOf(construct.Type.Name, expected) is Symbol.Variant variant ? variant.Owner : null;
        }

        private string? HiddenCaseOwnerHint(ConstructExpr construct)
        {
            var name = construct.Type.Name;
            if (typer.VisibleVariantOwners(name).Count > 0)
                return null;
            // The binder's injection scope decides the cases, so an extern's `Unexpected` counts.
            var owners = (
                    from module in _analysis.VisibleModules
                    from declaration in module.Declarations
                    where declaration is UnionDecl or ErrorDecl && VisibilityRules.IsImportable(declaration)
                    let owner = VariantDomains.DeclaredTypeName(declaration)!
                    where typer._module.Imports.Any(import =>
                            import.ModulePath == module.Name && import.TypeList.Count > 0 && !import.TypeList.Contains(owner))
                        && _analysis.BindTypeIn(TypeRef.Simple(owner, construct.Location), module.Name) is { } type
                        && _analysis.VariantDomainOf(type, typer.InjectionScope) is { } domain
                        && domain.TypeCaseOf(name) is null && domain.PayloadOf(name) is { Count: > 0 }
                    select new BoundTypeIdentity.Declared(module.Name, owner))
                .Distinct()
                .OrderBy(owner => $"{owner.ModuleName}.{owner.Name}", StringComparer.Ordinal)
                .ToList();
            if (owners.Count == 0)
                return null;

            List<string?> spellings = [.. owners.Select(owner => typer._module.Imports
                .Where(import => import.ModulePath == owner.ModuleName).SelectMany(ImportBindings.QualifiersOf)
                .Select(qualifier => $"{qualifier}.{owner.Name}.{name}")
                .FirstOrDefault(path => TypeRef.Simple(path, construct.Type.Location) is var spelled
                    && (_analysis.ConstructType(spelled) ?? ConstructedVariant(construct with { Type = spelled }, expected: null))?.Identity
                        == owner))];
            var modules = owners.Select(owner => owner.ModuleName).Distinct().ToList();
            return $": `{name}` is a case of {Join(owners.Select(owner => $"{owner.ModuleName}.{owner.Name}"))}, which the import "
                + $"{(modules.Count == 1 ? "list" : "lists")} of {Join(modules)} {(modules.Count == 1 ? "leaves" : "leave")} out"
                + (spellings.Contains(null) ? "" : "; write " + string.Join(" or ", spellings.Select(spelling => $"`{spelling} {{ … }}`")));

            static string Join(IEnumerable<string> labels)
            {
                var list = labels.Select(label => $"`{label}`").ToList();
                return list.Count == 1 ? list[0] : string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1];
            }
        }

        private bool ExpectedRejection(AstNode form, ImmutableDictionary<string, Symbol> env, BoundType? channel)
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
                || _analysis.BindTypeIn(TypeRef.Simple(domain.Name, form.Location), module) is not { } owner)
                return false;
            var symbol = new Symbol.Variant(owner, member.Name);
            var head = form switch { CallExpr call => call.Target, ConstructExpr construct => construct.Type, _ => form };
            _typed.RecordSymbol(head, symbol);
            _typed.RecordSymbol(form, symbol);
            _typed.RecordType(head, owner);
            switch (form)
            {
                case CallExpr call:
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        var field = i < member.Fields.Count ? member.Fields[i] : null;
                        typer.Source(call.Arguments[i], $"payload {i + 1} of variant '{target.Form.Spelling}'");
                        Value(call.Arguments[i], env, field is null ? null : _analysis.BindTypeIn(field.Type, module));
                    }
                    break;
                case ConstructExpr construct:
                    foreach (var assignment in construct.Assignments)
                    {
                        var field = assignment.Path.Count == 1 ? member.Fields.FirstOrDefault(f => f.Name == assignment.Path[0]) : null;
                        if (field is not null) typer.Source(assignment.Value, $"field '{field.Name}' of '{domain.Name}'");
                        Value(assignment.Value, env, field is null ? null : _analysis.BindTypeIn(field.Type, module));
                    }
                    break;
            }
            _typed.RecordType(form, owner);
            _typed.RecordConversion(form, Conversion.None.Instance);
            return true;
        }

        private bool ReadsAField(AstNode form, ImmutableDictionary<string, Symbol> env)
        {
            var site = sites.Find(form) ?? _current;
            return RejectionForms.FieldHeaded(
                form,
                name => env.TryGetValue(name, out var head) && head is not Symbol.Capability,
                name => site is { } bound ? ValueHeadedQualifiedNames.HeadType(bound, name) : null,
                _analysis);
        }

        private bool ReadsFunctionCheckValue(AstNode form, ImmutableDictionary<string, Symbol> env) =>
            typer._functionCheckHeads.Contains(form)
            && (Analysis.ObligationPolicy.ObligationPolicyFunctions.FunctionCheckReadsMemberValue(
                form is MemberAccessExpr,
                form is QualifiedIdentifierExpr path
                    && TransitionRejections.IsValue(env.GetValueOrDefault(path.Parts[0]), path.Parts[0]))
                || form is QualifiedIdentifierExpr example
                    && typer.ResolvePath(example.Parts, env, sites.Find(form) ?? _current)
                        is Symbol.Example or Symbol.Member { ExampleOwner: not null }
                || form is IdentifierExpr name && typer._clauseFreeCheckLeaves.Contains(form)
                    && TransitionRejections.IsValue(env.GetValueOrDefault(name.Name), name.Name));

        private static bool ReadsLocalRejectionHead(AstNode node, ImmutableDictionary<string, Symbol> env)
        {
            var head = node is CallExpr call ? call.Target : node;
            return head is IdentifierExpr id && TransitionRejections.IsValue(env.GetValueOrDefault(id.Name), id.Name)
                || head is QualifiedIdentifierExpr path
                    && TransitionRejections.IsValue(env.GetValueOrDefault(path.Parts[0]), path.Parts[0]);
        }

        private void OpaqueRejection(AstNode form, ImmutableDictionary<string, Symbol> env)
        {
            switch (form)
            {
                case CallExpr call:
                    foreach (var argument in call.Arguments) Value(argument, env, null);
                    break;
                case ConstructExpr construct:
                    foreach (var assignment in construct.Assignments) Value(assignment.Value, env, null);
                    break;
            }
            OpaqueRejectionHead(form);
        }

        private void OpaqueRejectionHead(AstNode form)
        {
            var validation = _analysis.BuiltInType("ValidationError", form.Location);
            var head = form switch
            {
                CallExpr call => call.Target,
                ConstructExpr construct => construct.Type,
                _ => form,
            };
            if (head is IdentifierExpr or QualifiedIdentifierExpr)
            {
                var kind = head is IdentifierExpr id ? id.Name : ((QualifiedIdentifierExpr)head).Parts[^1];
                _typed.RecordSymbol(head, new Symbol.Variant(validation, kind));
            }
            if (form is ConstructExpr { Type: var type })
                _typed.RecordType(type, validation);
            _typed.RecordType(form, validation);
            _typed.RecordConversion(form, Conversion.None.Instance);
            if (head == form && !typer._expectedRejections.Contains(form)
                && RejectionForms.Resolve(form) is { Owner: not null } written
                && RejectionHeads.Judge(written, ChannelSet.Empty, _analysis.RejectionScope)
                    .WrittenOwner?.PayloadOf(written.Variant) is { Count: > 0 } fields)
                PayloadHole(form, fields);
        }

        private static IEnumerable<AstNode> ReadMerges(AstNode value)
        {
            switch (value)
            {
                case ExprStatement statement:
                    foreach (var merge in ReadMerges(statement.Expression)) yield return merge;
                    break;
                case ListExpr list:
                    yield return list;
                    foreach (var merge in list.Elements.SelectMany(ReadMerges)) yield return merge;
                    break;
                case SomeExpr some:
                    foreach (var merge in ReadMerges(some.Value)) yield return merge;
                    break;
                case Block { TrailingExpr: { } trailing }:
                    foreach (var merge in ReadMerges(trailing)) yield return merge;
                    break;
                case IfExpr conditional when !Statements(conditional):
                    yield return conditional;
                    foreach (var merge in ReadMerges(conditional.ThenBranch).Concat(ReadMerges(conditional.ElseBranch))) yield return merge;
                    break;
                case MatchExpr match when !Statements(match):
                    yield return match;
                    foreach (var merge in match.Arms.SelectMany(arm => ReadMerges(arm.Body))) yield return merge;
                    break;
                case TableExpr table:
                    yield return table;
                    foreach (var merge in table.Rows.SelectMany(row => ReadMerges(row.Result))) yield return merge;
                    break;
                case ConstructExpr map when OpenMap(map):
                    yield return map;
                    break;
            }
        }

        private static bool Statements(AstNode node)
        {
            IEnumerable<AstNode> branches = node switch
            {
                MatchExpr match => match.Arms.Select(arm => arm.Body),
                IfExpr conditional => [conditional.ThenBranch, conditional.ElseBranch],
                _ => [],
            };
            return branches.All(StatementBranch);
        }

        private static bool StatementBranch(AstNode branch) =>
            (branch is ExprStatement { Expression: var inner } ? inner : branch) switch
            {
                Block { TrailingExpr: null } => true,
                Block { TrailingExpr: MatchExpr or IfExpr } block => Statements(block.TrailingExpr!),
                MatchExpr nested => Statements(nested),
                ReturnStatement or RejectStatement or EmitStatement or LetStatement or IfStatement => true,
                _ => false,
            };

        private FunctionDecl? CalledFunction(CallExpr call) =>
            _typed.SymbolOf(call.Target) is Symbol.Declaration declaration && !typer.NamesAHiddenFunction(declaration)
                ? typer.FunctionNamed(declaration.Module, declaration.Name)
                : null;

        private void PathPrefixes(QualifiedIdentifierExpr path, ImmutableDictionary<string, Symbol> env)
        {
            for (var count = path.Parts.Count - 1; count >= 2; count--)
            {
                var prefix = new QualifiedIdentifierExpr([.. path.Parts.Take(count)], path.Location);
                switch (typer.ResolvePath(prefix.Parts, env, _current))
                {
                    case Symbol.Member prefixMember
                        when (prefixMember.Owner is null || ValueHead(path.Parts, env, _current))
                        && _analysis.ConstructType(TypeRef.Simple(string.Join(".", prefix.Parts.Take(count - 1)))) is { } rejectionOwner
                        && !_analysis.NamesAnExample(prefix.Parts, count - 1)
                        && _analysis.InlineRejectionOwner(rejectionOwner, prefix.Parts[^1]) is { } declaringOwner
                        && !HeadValueDeclares(path.Parts, env)
                        && (rejectionOwner.Identity != declaringOwner || ValueHead(path.Parts, env, _current)):
                        _typed.RecordPathPrefixRejection(path.Location, count, declaringOwner);
                        break;
                    case Symbol.Member member:
                        if (count == 2 && member.Owner is { } headType)
                            _typed.RecordPathPrefix(path.Location, 1, headType);
                        if (SymbolType(member, prefix) is { } type)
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
                    ? typer.Reader.Synthesize(new IdentifierExpr(parts[0], new SourceLocation(0, 0)),
                        at.Scope, at.Types, at.BoundTypes, _analysis, at.Binders)
                    : null);
            return headType is null || _analysis.MemberTypeOf(headType, parts[1]) is not null;
        }

        private BoundType? SymbolType(Symbol symbol, AstNode node) => symbol switch
        {
            Symbol.ArmBinder binder => _typed.TypeOf(binder.Binder),
            Symbol.Variant variant => _analysis.Relocate(variant.Owner, node.Location),
            Symbol.Let let => _typed.TypeOf(let.Statement),
            Symbol.LambdaParam parameter => _typed.TryGetLambdaParameter(parameter.Lambda, out var type) ? type : null,
            Symbol.Example example => _analysis.Relocate(example.Owner, node.Location),
            Symbol.Member { Owner: { } owner, Name: var member } =>
                _analysis.MemberTypeOf(owner, member) ?? MemberRead(owner, member, node) ?? HirReader.AliasValue(owner, member, _analysis),
            Symbol.Member { Owner: null } when node is QualifiedIdentifierExpr path =>
                _analysis.InlineRejectionValueMemberTypeOf(path.Parts),
            Symbol.Capability capability when Capabilities.DeclaredType(capability.Name) is { } slot =>
                _analysis.BindType(slot),
            _ => null,
        };

        private bool TakesItsSlot(AstNode node, ImmutableDictionary<string, Symbol> env) => node switch
        {
            IdentifierExpr id => BareVariantName(id.Name, env) || typer.SubjectMemberSpelledLikeAVariant(id.Name, env),
            CallExpr { Target: IdentifierExpr target } => BareVariantName(target.Name, env) && typer.FunctionSymbol(target.Name) is null,
            ConstructExpr { Type.Name: var name } construct => !name.Contains('.')
                && _analysis.ConstructType(construct.Type) is null && BareVariantName(name, env),
            CallExpr { Arguments: [var seed, LambdaExpr] } call when CalledMember(call.Target) == "fold" =>
                HoleShaped(seed) || TakesItsSlot(seed, env),
            QualifiedIdentifierExpr path => UnspelledGenericVariant(path, env),
            CallExpr { Target: QualifiedIdentifierExpr path } => UnspelledGenericVariant(path, env),
            _ => false,
        };

        private BoundType? InstantiatedBinding(AstNode node)
        {
            if (node is not IdentifierExpr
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
                      && _analysis.DeclarationOf(resolved) is { Arity: > 0, Declaration: ShapeDecl or EntityDecl });

        private bool UnfinishedWithin(BoundType type) => Unfinished(type) || type.TypeArguments.Any(UnfinishedWithin);

        private static bool MentionsTypeParameter(BoundType type) =>
            type.Identity is BoundTypeIdentity.TypeParameter || type.TypeArguments.Any(MentionsTypeParameter);

        private bool UnspelledGenericVariant(QualifiedIdentifierExpr path, ImmutableDictionary<string, Symbol> env) =>
            path is { Parts.Count: 2, HeadTypeArguments.Count: 0 } && !ValueHead(path.Parts, env, _current)
            && _analysis.ConstructType(TypeRef.Simple(path.Parts[0], path.Location)) is { } owner
            && _analysis.GenericUnionOf(owner) is not null
            && _analysis.VariantDomainOf(owner, typer.InjectionScope)?.Declares(path.Parts[1]) == true;

        private bool BareVariantName(string name, ImmutableDictionary<string, Symbol> env) =>
            !env.ContainsKey(name) && _current?.Binders.Contains(name) != true && typer.VisibleVariantOwners(name).Count > 0;

        private static string? CalledMember(AstNode target) => target switch
        {
            MemberAccessExpr member => member.MemberName,
            QualifiedIdentifierExpr { Parts.Count: > 1 } path => path.Parts[^1],
            _ => null,
        };

        private void RecordMappedResults(AstNode value)
        {
            var node = value is ExprStatement { Expression: var expression } ? expression : value;
            _typed.RecordMappedResult(node);
            if (ResultFlow.Branches(node))
            {
                foreach (var leaf in ResultFlow.Leaves(node))
                    RecordMappedResults(leaf);
                return;
            }
            switch (node)
            {
                case SomeExpr some:
                    RecordMappedResults(some.Value);
                    return;
                case ListExpr literal:
                    foreach (var element in literal.Elements)
                        RecordMappedResults(element);
                    return;
                case CallExpr { Arguments: [var repeated, _] } when ListBuilders.IsRepeat(node):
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

        private static bool LiteralShaped(AstNode node) => node switch
        {
            LiteralExpr => true,
            UnaryExpr { Operator: "-", Operand: LiteralExpr } => true,
            SomeExpr some => LiteralShaped(some.Value),
            // A list of constants: `[Some(4), None]` beside a declared list.
            ListExpr list => list.Elements.Count > 0 && list.Elements.All(item => LiteralShaped(item) || HoleShaped(item)),
            _ => false,
        };

        private static bool HoleShaped(AstNode node) => node switch
        {
            NoneExpr => true,
            ListExpr list => list.Elements.All(HoleShaped),
            SomeExpr some => HoleShaped(some.Value),
            IfExpr conditional => HoleShaped(conditional.ThenBranch) && HoleShaped(conditional.ElseBranch),
            MatchExpr match => match.Arms.All(arm => HoleShaped(arm.Body)),
            CallExpr { Target: QualifiedIdentifierExpr { Parts: ["List", "Repeat"] }, Arguments: [var repeated, _] } =>
                HoleShaped(repeated),
            Block { TrailingExpr: { } trailing } => HoleShaped(trailing),
            ExprStatement statement => HoleShaped(statement.Expression),
            _ => false,
        };

        private BoundType? ElementJoin(ListExpr list) => Results(list.Elements, list);

        private BoundType? JoinedParts(IReadOnlyList<AstNode> parts, AstNode at, Func<AstNode, BoundType?>? judged) =>
            judged is null ? Results(parts, at)
            : parts.Select(judged).ToList() is var types && types.All(type => type is not null)
                ? TypesJoin([.. types.OfType<BoundType>()], at)
                : null;

        private bool BindEvidence(BoundType pattern, BoundType actual, string module, string declaration,
            Dictionary<string, List<BoundType>> bindings, AstNode at)
        {
            var agrees = true;
            var found = _evidencePairs.GetOrCreateValue(bindings);
            void Refuse(BoundType earlier, BoundType other, IReadOnlyList<ConversionLattice.SiblingPair> pairs)
            {
                WithdrawSlotRefusals(at, pairs);
                foreach (var pair in pairs)
                    SiblingHole(at, SiblingJoinMessage(pair));
                if (_holes.Exists(hole => ReferenceEquals(hole.Node, at) && hole.Code == DiagnosticCodes.DistinctAliasMixing))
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

        private void WithdrawSlotRefusals(AstNode at, IReadOnlyList<ConversionLattice.SiblingPair> pairs)
        {
            var index = _holes.FindIndex(hole => ReferenceEquals(hole.Node, at));
            if (index >= 0
                && _holes[index].Code is DiagnosticCodes.DeclaredTypeMismatch or DiagnosticCodes.DistinctAliasMixing
                && _expectedAt.TryGetValue(at, out var slot)
                && _typed.TypeOf(at) is { } source
                && ConversionLattice.Siblings(source, slot, _analysis) is { } held
                && pairs.Any(pair => SamePair(pair, held)))
                Retract(index, index + 1);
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

        private void RetractHolesWithin(int start, IReadOnlyList<AstNode> values)
        {
            for (var index = _holes.Count - 1; index >= start; index--)
            {
                var node = _holes[index].Node;
                if (!values.Any(value => ReferenceEquals(value, node) || Holds(value, node, 0, int.MaxValue)))
                    continue;
                _followers.Add(node);
                Retract(index, index + 1);
            }
        }

        private static bool SamePair(ConversionLattice.SiblingPair left, ConversionLattice.SiblingPair right) =>
            ModuleAnalysis.SameType(left.Value, right.Value) && ModuleAnalysis.SameType(left.Slot, right.Slot)
            || ModuleAnalysis.SameType(left.Value, right.Slot) && ModuleAnalysis.SameType(left.Slot, right.Value);

        private bool RefuseInheritedEvidence(AstNode node)
        {
            if (GenericFields(node) is not (var module, var declaration, _, _, _, var fields))
                return false;
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            var withdrawn = new List<(ReportedHole Hole, bool Declaration)>();
            for (var index = _holes.Count - 1; index >= 0; index--)
            {
                var hole = _holes[index];
                if (hole.Code == DiagnosticCodes.DeclaredTypeMismatch
                    && fields.Any(part => ReferenceEquals(part.Value, hole.Node) || Holds(part.Value, hole.Node, 0, int.MaxValue)))
                {
                    withdrawn.Add((hole, _declarationHoles.Contains(hole.Node)));
                    Retract(index, index + 1);
                }
            }
            var refused = false;
            foreach (var (pattern, value, _) in fields)
                if (_typed.TypeOf(value) is { } actual && !BindEvidence(pattern, actual, module, declaration, bindings, value))
                    refused = true;
            bool Agrees(BoundType pattern) => pattern.Identity is BoundTypeIdentity.TypeParameter parameter
                ? !bindings.TryGetValue(parameter.Name, out var evidence) || ConversionLattice.SiblingsAmong(evidence, _analysis) is null
                : pattern.TypeArguments.All(Agrees);
            var readersSlot = _pinnedValues > 0 && (!_peerSlot.TryGetValue(node, out var given) || given is null);
            for (var i = withdrawn.Count - 1; i >= 0; i--)
            {
                var (hole, declarationHole) = withdrawn[i];
                if (refused && (readersSlot || !fields.Any(part => Agrees(part.Pattern)
                        && (ReferenceEquals(part.Value, hole.Node) || Holds(part.Value, hole.Node, 0, int.MaxValue)))))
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
            List<(BoundType Pattern, AstNode Value, string Name)> Fields)? GenericFields(AstNode node)
        {
            IEnumerable<FieldAssignment> assignments;
            IReadOnlyList<FieldDecl>? declared;
            string module, declaration;
            IReadOnlyList<string> parameters;
            BoundType owner;
            if (node is ConstructExpr open && OpenGeneric(open) is { } generic)
                (assignments, declared, module, declaration, parameters, owner) =
                    (open.Assignments, _analysis.ConstructFields(open.Type), generic.Module, generic.Name, generic.Parameters, generic.Owner);
            else if (node is ConstructExpr brace && GenericBraceVariant(brace, null) is { } variant)
            {
                (module, declaration, parameters) = _analysis.GenericUnionOf(variant.Owner)!.Value;
                owner = _analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner;
                (assignments, declared) = (brace.Assignments, _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant.Name));
            }
            else
                return null;
            var fields = new List<(BoundType Pattern, AstNode Value, string Name)>();
            foreach (var assignment in assignments)
                if (assignment.Path.Count == 1 && declared?.FirstOrDefault(f => f.Name == assignment.Path[0]) is { } field
                    && _analysis.BindType(field.Type) is { } pattern)
                    fields.Add((pattern, assignment.Value, field.Name));
            return (module, declaration, owner, parameters, node is ConstructExpr shape && OpenGeneric(shape) is not null, fields);
        }

        private void GivePeerSlots(AstNode node, BoundType? given)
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
            IReadOnlyList<AstNode> parts = node switch
            {
                ListExpr list => list.Elements,
                ConstructExpr map when OpenMap(map) => map.Assignments.Select(entry => entry.Value).ToList(),
                IfExpr or MatchExpr or TableExpr => ResultFlow.Leaves(node).ToList(),
                _ => [],
            };
            if (given is not null)
            {
                var part = node switch
                {
                    ListExpr => _analysis.ResolveBaseType(given)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] } ? element : null,
                    ConstructExpr => _analysis.ResolveBaseType(given)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments: [_, var entry] } ? entry : null,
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

        private BoundType? OwnType(AstNode part) =>
            typer._unpinnedTypes.TryGetValue(part, out var type) ? type : null;

        public void KeepUnpinnedTypes()
        {
            if (typer._contextFreeMerges.Count == 0) return;
            void Keep(AstNode node)
            {
                typer._unpinnedTypes[node] = _typed.TypeOf(node);
                foreach (var child in AstWalk.Children(node)) Keep(child);
            }
            foreach (var let in _unfinishedLets) Keep(let.Value);
        }

        private bool HoldsARefusedConstruction(AstNode value, bool throughMaps = true) =>
            typer._contextFreeMerges.Count > 0
            && (typer._contextFreeMerges.Contains(value) && GenericFields(value) is not null
                || (throughMaps || value is not ConstructExpr map || !OpenMap(map))
                && AstWalk.Children(value).Any(child => HoldsARefusedConstruction(child, throughMaps)));

        private bool RefuseSiblingMerge(AstNode node)
        {
            IEnumerable<IEnumerable<AstNode>> groups = node switch
            {
                IfExpr or MatchExpr or TableExpr => [ResultFlow.Leaves(node)],
                ListExpr list => [list.Elements],
                ConstructExpr map when OpenMap(map) =>
                    [map.Assignments.Select(entry => entry.Key!), map.Assignments.Select(entry => entry.Value)],
                CallExpr { Arguments: [var seed, LambdaExpr { Body: LambdaExpr step }] } call
                    when CalledMember(call.Target) == "fold" => [[seed, step.Body]],
                _ => [],
            };
            var refused = false;
            foreach (var group in groups)
            {
                var results = group.SelectMany(ResultFlow.Leaves)
                    .Select(result => (Leaf: result, Type: _typed.TypeOf(result)))
                    .Where(result => result.Type is not null).Select(result => (result.Leaf, result.Type!)).ToList();
                if (SiblingJoin(results, _analysis) is not { } refusal)
                    continue;
                for (var index = _holes.Count - 1; index >= 0; index--)
                {
                    var hole = _holes[index];
                    if (hole.Code is not (DiagnosticCodes.DeclaredTypeMismatch or DiagnosticCodes.DistinctAliasMixing)
                        || !new[] { refusal.Earlier, refusal.Other }.Any(part => ReferenceEquals(part, hole.Node)
                            || Holds(part, hole.Node, 0, int.MaxValue))
                        || !_expectedAt.TryGetValue(hole.Node, out var slot)
                        || _typed.TypeOf(hole.Node) is not { } source
                        || ConversionLattice.Siblings(source, slot, _analysis) is not { } pair)
                        continue;
                    if (SamePair(pair, refusal.Pair))
                        Retract(index, index + 1);
                }
                Hole(refusal.Other, SiblingJoinMessage(refusal.Pair), DiagnosticCodes.DistinctAliasMixing);
                if (!refused)
                    _typed.RecordJoin(node, new BranchJoin(false, null, false, results) { RefusedSiblings = true },
                        new BranchDisagreement(node, refusal.Other, refusal.Pair.Value, refusal.Pair.Slot,
                            ConversionLattice.Judge(refusal.Pair.Value, refusal.Pair.Slot, _analysis)));
                refused = true;
            }
            if (refused) Hole(node, null);
            return refused;
        }

        private void Children(AstNode node, ImmutableDictionary<string, Symbol> env, BoundType? type, BoundType? expected)
        {
            switch (node)
            {
                case IdentifierExpr or QualifiedIdentifierExpr or LiteralExpr or NoneExpr or ItExpr:
                    return;
                case CallExpr call:
                {
                    _callTargets.Add(call.Target);
                    if (typer._transitionHeads.TryGetValue(call, out var genericRow)
                        && genericRow.Generic is { } generic && call.Target is IdentifierExpr genericEntry)
                    {
                        _typed.RecordSymbol(genericEntry, new Symbol.Transition(genericRow.Owner, genericRow.Entry));
                        GenericRow(call, genericRow, generic, env);
                        return;
                    }
                    if (typer._transitionHeads.TryGetValue(call, out var transition) && call.Target is IdentifierExpr entry)
                    {
                        // A row's head names an entry of its block (#743, D15).
                        if (transition.Entries.Contains(transition.Entry, StringComparer.Ordinal))
                            _typed.RecordSymbol(entry, new Symbol.Transition(transition.Owner, transition.Entry));
                        else
                            Hole(entry, $"`{transition.Entry}` names no transition of "
                                + $"`{transition.Owner?.Name.Format() ?? "its block"}`; the block declares "
                                + (transition.Entries.Count == 0
                                    ? "none"
                                    : string.Join(", ", transition.Entries.Select(name => $"`{name}`"))));
                    }
                    else
                        Callee(call, env, expected);
                    if (_typed.SymbolOf(call.Target) is Symbol.Declaration called)
                        _typed.RecordSymbol(call, called);
                    var slots = CallSlots(call, expected);
                    if (_inherited.Contains(call) && GenericVariant(call) is { } inheritedVariant
                        && GenericPayloadOf(inheritedVariant) is { } inheritedPayload)
                        for (var i = 0; i < call.Arguments.Count && i < inheritedPayload.Count; i++)
                            if (_analysis.BindType(inheritedPayload[i].Type) is { } declaredPayload && MentionsTypeParameter(declaredPayload))
                                Inherit(call.Arguments[i]);
                    if (CalledMember(call.Target) is "add" or "set" && KeepsElement(call)
                        && ReceiverOf(call.Target) is { } built && !DeclaredReceiver(built, env)
                        && !(expected is not null && !_inherited.Contains(call)
                             && IntrinsicMember(call.Target)?.Receiver is { } receiverType
                             && ModuleAnalysis.SameType(receiverType, expected)))
                        foreach (var item in call.Arguments) Inherit(item);
                    var alias = _analysis.AliasCall(call.Target, _current?.Binders);
                    if (CalledFunction(call) is not null)
                        foreach (var argument in call.Arguments) _functionArguments.Add(argument);
                    var intrinsic = IntrinsicMember(call.Target);
                    if (call.Target is MemberAccessExpr { Object: var dependency } && HoleBeneath(dependency)
                        && _typed.HasSiblingRefusalBelow(dependency, _analysis))
                    {
                        foreach (var lambda in call.Arguments.OfType<LambdaExpr>()) _followers.Add(lambda);
                        if (CalledMember(call.Target) is "add" or "set")
                            foreach (var item in call.Arguments) _followers.Add(item);
                    }
                    if (call.Target is MemberAccessExpr { Object: var untyped } && _untyped.Contains(untyped))
                        foreach (var lambda in call.Arguments.OfType<LambdaExpr>())
                            for (AstNode at = lambda; at is LambdaExpr follower; at = follower.Body)
                                _untyped.Add(follower);
                    if (intrinsic is { Receiver: { } receiver })
                    {
                        _typed.RecordReceiver(call, receiver);
                        if (typer.ReceiverFunction(call, intrinsic.Value.Name) is { } applied)
                        {
                            _typed.RecordReceiverFunction(call, applied);
                            foreach (var argument in call.Arguments) _functionArguments.Add(argument);
                        }
                    }
                    var seedIndex = intrinsic is { Name: "fold" } && call.Arguments.Count == 2 ? 0 : -1;
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        if (i == seedIndex + 1 && seedIndex >= 0 && call.Arguments[i] is LambdaExpr seeded
                            && _typed.TypeOf(call.Arguments[seedIndex]) is null
                            && _typed.HasSiblingRefusalBelow(call.Arguments[seedIndex], _analysis))
                        {
                            _followers.Add(seeded);
                            if (seeded.Body is LambdaExpr inner) _followers.Add(inner);
                        }
                        if (i == seedIndex + 1 && seedIndex >= 0 && call.Arguments[i] is LambdaExpr step)
                        {
                            if (FoldAccumulator(call, call.Arguments[seedIndex], expected, intrinsic?.Receiver) is { } accumulator)
                            {
                                _lambdaHints[step] = accumulator;
                                _foldAccumulators[call] = accumulator;
                                if (step.Body is LambdaExpr next && !_lambdaResults.ContainsKey(next))
                                {
                                    _lambdaResults[next] = accumulator;
                                    typer.Source(next.Body, "the seed of 'fold'");
                                    if (expected is null || _inherited.Contains(call)) Inherit(next.Body);
                                }
                            }
                            if (step.Body is LambdaExpr foldedElement && !_lambdaHints.ContainsKey(foldedElement)
                                && intrinsic is { Receiver: { } foldReceiver }
                                && IntrinsicCallSignatures.CollectionOperation("fold") is { } foldContract
                                && IntrinsicCallSignatures.ResolveCollectionReceiver(foldContract, foldReceiver, _analysis)?.Element is { } foldElement)
                                _lambdaHints[foldedElement] = foldElement;
                        }
                        // A `map` callback's result is an element of the slot.
                        if (intrinsic is { Name: var mapped } && call.Arguments[i] is LambdaExpr mapper
                            && IntrinsicCallSignatures.CollectionOperation(mapped) is { ResultKind: CollectionResultKind.LambdaList }
                            && Argument(expected, "List", 0, 1) is { } produced)
                        {
                            _lambdaResults[mapper] = produced;
                            _mappedLists[call] = _analysis.BuiltInType("List", [produced], call.Location);
                        }
                        if (intrinsic is { Name: var walked, Receiver: { } walkedReceiver }
                            && call.Arguments[i] is LambdaExpr walker && !_lambdaHints.ContainsKey(walker)
                            && IntrinsicCallSignatures.CollectionOperation(walked) is
                                { CallbackKind: CollectionCallbackKind.Element, CallbackArgumentIndex: var callbackAt } walkContract
                            && callbackAt == i
                            && IntrinsicCallSignatures.ResolveCollectionReceiver(walkContract, walkedReceiver, _analysis)?.Element is { } walkedElement)
                            _lambdaHints[walker] = walkedElement;
                        // `reduce`'s accumulator and elements share the receiver's element type.
                        if (intrinsic is { Name: "reduce" } reduce
                            && call.Arguments is [LambdaExpr combine]
                            && ReducedElement(reduce.Receiver, combine) is { } element)
                        {
                            _lambdaHints[combine] = element;
                            if (combine.Body is LambdaExpr next)
                            {
                                if (!_lambdaHints.ContainsKey(next))
                                    _lambdaHints[next] = element;
                                if (!_lambdaResults.ContainsKey(next))
                                {
                                    _lambdaResults[next] = element;
                                    typer.Source(next.Body, "the element type of 'reduce'");
                                    if (expected is null || _inherited.Contains(call)) Inherit(next.Body);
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
                        if (call.Arguments[i] is LambdaExpr callback && intrinsic is { Name: var operation }
                            && IntrinsicCallSignatures.CollectionOperation(operation) is { } contract
                            && ReceiverOf(call.Target) is { } source)
                        {
                            var sourceDeclared = DeclaredReceiver(source, env);
                            if (contract.CallbackKind == CollectionCallbackKind.Element && contract.CallbackArgumentIndex == i)
                                Parameterised(callback, sourceDeclared);
                            else if (contract.CallbackKind == CollectionCallbackKind.Fold && i == seedIndex + 1 && seedIndex >= 0)
                            {
                                Parameterised(callback, DeclaredReceiver(call.Arguments[seedIndex], env)
                                    || expected is not null && !_inherited.Contains(call));
                                if (callback.Body is LambdaExpr folded) Parameterised(folded, sourceDeclared);
                            }
                            else if (contract.CallbackKind == CollectionCallbackKind.Reduce)
                            {
                                Parameterised(callback, sourceDeclared);
                                if (callback.Body is LambdaExpr combined) Parameterised(combined, sourceDeclared);
                            }
                        }
                        Value(call.Arguments[i], env, slot, i == 0 ? alias?.AliasType : null);
                    }
                    return;
                }
                case MemberAccessExpr member:
                    if (member.MemberName is not ("Value" or "Text")) typer._wantsPayload.Add(member.Object);
                    Value(member.Object, env, null);
                    return;
                case FieldAssignment { Path: [var name] } named:
                    Value(named.Value, env,
                        expected ?? (Capabilities.DeclaredType(name) is { } capability ? _analysis.BindType(capability) : null));
                    return;
                case BinaryExpr binary:
                {
                    typer._rowSlots.Add(binary.Left);
                    typer._rowSlots.Add(binary.Right);
                    typer._wantsPayload.Add(binary.Left);
                    typer._wantsPayload.Add(binary.Right);
                    _typed.RecordOperand(binary.Left);
                    _typed.RecordOperand(binary.Right);
                    if (binary.Operator is "&&" or "||")
                    {
                        var operand = $"an operand of `{binary.Operator}`";
                        Value(binary.Left, env, Condition(binary.Left, operand));
                        Value(binary.Right, env, Condition(binary.Right, operand));
                        return;
                    }
                    if (binary.Operator is "==" or "!=" && (HoleShaped(binary.Left) || HoleShaped(binary.Right))
                        && ConstantListJoin.Join(binary.Left, binary.Right, ConstantType, _analysis) is { } joined)
                    {
                        Value(binary.Left, env, joined);
                        Value(binary.Right, env, joined);
                        return;
                    }
                    var equality = binary.Operator is "==" or "!=";
                    var comparison = equality || binary.Operator is "<" or "<=" or ">" or ">=";
                    if (comparison)
                        KeepsOptionBeside(binary.Left, binary.Right);
                    bool Takes(AstNode operand) => HoleShaped(operand)
                        || equality && TakesItsSlot(operand, env)
                        || comparison && LiteralShaped(operand) && LiteralShapes.AsNumericLiteral(operand) is null
                            && !WholeNumberConstants.TryLiteral(operand, out _);
                    // A hole takes before a literal: `None < Some(2)`.
                    if (Takes(binary.Left)
                        && (!Takes(binary.Right) || HoleShaped(binary.Left) && !HoleShaped(binary.Right)))
                    {
                        var right = Value(binary.Right, env, null);
                        Value(binary.Left, env, right);
                    }
                    else
                    {
                        var left = Value(binary.Left, env, null);
                        Value(binary.Right, env,
                            Takes(binary.Right) && (!Takes(binary.Left) || HoleShaped(binary.Right)) ? left : null);
                    }
                    if (comparison && SubjectPathOf(binary.Left, env) is { } path
                        && string.Equals(path, SubjectPathOf(binary.Right, env), StringComparison.Ordinal))
                        Hole(binary,
                            $"`{binary.Operator}` compares the member `{path}` of the result with itself, so the row "
                            + "holds or fails whatever the result is; compare it with a value",
                            DiagnosticCodes.SelfComparison);
                    return;
                }
                case UnaryExpr unary:
                    typer._wantsPayload.Add(unary.Operand);
                    Value(unary.Operand, env,
                        unary.Operator is "not" or "!" ? Condition(unary.Operand, $"the operand of `{unary.Operator}`") : null);
                    return;
                case IfExpr conditional:
                {
                    Value(conditional.Condition, env, Condition(conditional.Condition, "an `if` condition"));
                    var mark = _holes.Count;
                    BoundType? then, otherwise;
                    int middle;
                    var elseFirst = expected is null && HoleShaped(conditional.ThenBranch) && !HoleShaped(conditional.ElseBranch);
                    if (elseFirst)
                    {
                        otherwise = Value(conditional.ElseBranch, env, null);
                        middle = _holes.Count;
                        then = EmptyResult(conditional.ThenBranch, conditional, env, otherwise);
                    }
                    else
                    {
                        then = Value(conditional.ThenBranch, env, expected);
                        middle = _holes.Count;
                        otherwise = expected is null && HoleShaped(conditional.ElseBranch)
                            ? EmptyResult(conditional.ElseBranch, conditional, env, then)
                            : Value(conditional.ElseBranch, env, expected);
                    }
                    if (then is null || otherwise is null)
                        RetryAtJoin([(conditional.ThenBranch, env, mark, _holes.Count), (conditional.ElseBranch, env, mark, mark)],
                            [conditional.ThenBranch, conditional.ElseBranch], conditional, expected);
                    else
                        MapsAtJoin(elseFirst
                                ? [(conditional.ElseBranch, env, mark, middle), (conditional.ThenBranch, env, middle, _holes.Count)]
                                : [(conditional.ThenBranch, env, mark, middle), (conditional.ElseBranch, env, middle, _holes.Count)],
                            conditional, expected);
                    return;
                }
                case IndexExpr index:
                    Value(index.Collection, env, null);
                    Value(index.Index, env, null);
                    return;
                case ListExpr list:
                {
                    var element = Argument(expected, "List", 0, 1)
                        ?? (expected is not null && IsBuiltIn(expected, "Bytes") ? _analysis.BuiltInType("Integer", list.Location) : null);
                    foreach (var item in list.Elements.Where(item => element is not null || !HoleShaped(item)))
                        Value(item, env, element);
                    if (element is not null || !list.Elements.Any(HoleShaped)) return;
                    var typed = list.Elements.Where(item => !HoleShaped(item)).ToList();
                    var judged = JoinTypeOf(list.Elements);
                    var known = judged is not null && Results(typed, list, judged) is null
                        ? null
                        : Results(typed, list);
                    foreach (var item in list.Elements.Where(HoleShaped))
                    {
                        if (known is null && LandsAtJoin(judged, item)) Hole(item, null);
                        else Value(item, env, known);
                    }
                    return;
                }
                case SomeExpr some:
                    Value(some.Value, env,
                        Argument(expected, "Option", 0, 1));
                    return;
                case RoundedExpr rounded:
                    Value(rounded.Operand, env, null);
                    if (rounded.Increment is not null) Value(rounded.Increment, env, null);
                    return;
                case WithExpr with:
                {
                    var baseType = Value(with.Base, env, expected);
                    foreach (var assignment in with.Assignments)
                        Assignment(assignment, env, baseType);
                    return;
                }
                case ConstructExpr construct:
                    Construct(construct, env, type);
                    return;
                case LambdaExpr lambda:
                    Lambda(lambda, env);
                    return;
                case MatchExpr match:
                    Match(match, env, expected);
                    return;
                case TableExpr table:
                    Table(table, env, expected);
                    return;
                default:
                    foreach (var child in AstWalk.Children(node))
                        Value(child, env, null);
                    return;
            }
        }

        private BoundType? EmptyListAtItsContract(MemberAccessExpr member) =>
            ListBuilders.AlwaysEmpty(member.Object)
            && IntrinsicCallSignatures.Named(member.MemberName)
                .Any(signature => signature.ReceiverKind == IntrinsicReceiverKind.StringList)
                ? typer._analysis.BuiltInType(
                    "List", [typer._analysis.BuiltInType("String", member.Location)], member.Location)
                : null;

        private void Callee(CallExpr call, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var target = call.Target;
            switch (target)
            {
                case ItExpr when rowOwner is not null:
                    var applied = new Symbol.Declaration(typer._module.Name, rowOwner.Name);
                    // The engine's typing reads `it(…)` as the call `F(…)` it once rewrote it to, where a member,
                    // binder or parameter named `F` shadows the function, to keep the verdicts of those claims on
                    // purpose: the call then names what the shadowing name names, and takes no slots, type or handling
                    // of the function's.
                    if (typer._analysis.ReadsShadowedSubjectsByName && env.TryGetValue(rowOwner.Name, out var shadowing))
                    {
                        _typed.RecordSymbol(target, shadowing);
                        _typed.RecordSubjectReadByName(target, applied);
                        return;
                    }
                    _typed.RecordSymbol(target, applied);
                    return;
                case IdentifierExpr or QualifiedIdentifierExpr:
                {
                    var outer = _current;
                    _current = sites.Find(target) ?? _current;
                    if (typer.ResolveCallee(target, env, _current, expected) is { } symbol)
                    {
                        _typed.RecordSymbol(target, symbol);
                        // The receiver of a dotted call stays the option it is written as; its read takes the value.
                        if (target is QualifiedIdentifierExpr guarded && typer._guardedPrefixes.TryGetValue(guarded, out var written))
                            _typed.RecordPathPrefix(guarded.Location, guarded.Parts.Count - 1, written);
                        if (target is QualifiedIdentifierExpr path && symbol is Symbol.Member)
                        {
                            PathPrefixes(path, env);
                            if (env.TryGetValue(path.Parts[0], out var head))
                                _typed.RecordPathHead(path, head);
                        }
                    }
                    else
                        Hole(target, typer._rejectionTargets.Contains(target)
                            ? null
                            : $"`{TrulicExpressionFormatter.Format(target)}` names nothing callable here");
                    _current = outer;
                    return;
                }
                case MemberAccessExpr member:
                    if (!_analysis.TakesAReceiver(member.MemberName)) typer._wantsPayload.Add(member.Object);
                    var receiverExpected = expected is not null
                        && (IsBuiltIn(expected, "Map")
                            || IsBuiltIn(expected, "List") && member.MemberName == "add"
                               && ListBuilders.Leaves(member.Object).Any())
                        && IntrinsicCallSignatures.CollectionOperation(member.MemberName) is
                            { ResultKind: CollectionResultKind.Receiver }
                            ? _analysis.ResolveBaseType(expected)?.Base
                            : EmptyListAtItsContract(member);
                    if (receiverExpected is null && !IntrinsicMemberCalls.IsReserved(member.MemberName)
                        && typer.FunctionSymbol(member.MemberName) is { } declared
                        && typer.FunctionNamed(declared.Module, declared.Name) is { Kind: not FunctionKind.Extern } function
                        && function.Params.Count == call.Arguments.Count + 1
                        && _analysis.BindTypeIn(function.Params[0].Type, declared.Module) is { } declaredReceiver)
                    {
                        typer.Source(member.Object, $"parameter '{function.Params[0].Name}' of "
                            + CalleeSpelled(new IdentifierExpr(member.MemberName, member.Location), "function"));
                        Value(member.Object, env, declaredReceiver, receiver: true);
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
                    var merges = new HashSet<AstNode>(typer._contextFreeMerges, ByReference.Instance);
                    var inherited = new HashSet<AstNode>(_inherited, ByReference.Instance);
                    var followers = new HashSet<AstNode>(_followers, ByReference.Instance);
                    Value(member.Object, env, null);
                    if (_typed.TypeOf(member.Object) is not { } own
                            ? _typed.HasSiblingRefusalBelow(member.Object, _analysis)
                            : UnfinishedWithin(own) || ConversionLattice.Between(own, receiverSlot, _analysis) is not null)
                    {
                        Retract(start, _holes.Count);
                        typer._contextFreeMerges.RemoveWhere(node => !merges.Contains(node));
                        _inherited.RemoveWhere(node => !inherited.Contains(node));
                        _followers.RemoveWhere(node => !followers.Contains(node));
                        foreach (var node in WithinReceiver(member.Object)) _typed.ForgetJoin(node);
                        typer.Source(member.Object, $"parameter '{receiverParameter.Name}' of "
                            + CalleeSpelled(new IdentifierExpr(member.MemberName, member.Location), "function"));
                        Value(member.Object, env, receiverSlot);
                    }
                    return;
                default:
                    Value(target, env, null);
                    return;
            }
        }

        // A completed-call context is not a destination for a written receiver's stored conversion.
        private void ReceiverValue(MemberAccessExpr member, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var outer = _writtenMapReceivers;
            HashSet<AstNode>? projected = null;
            if (expected is not null && IsBuiltIn(expected, "Map")
                && IntrinsicMemberCalls.IsReserved(member.MemberName)
                && IntrinsicCallSignatures.CollectionOperation(member.MemberName) is { ResultKind: CollectionResultKind.Receiver } contract)
                _writtenMapReceivers = projected = new HashSet<AstNode>(ResultFlow.Leaves(member.Object).Where(leaf =>
                    leaf is ConstructExpr { Type: { Name: "Map", TypeArgs.Count: > 0 } } written
                    && _analysis.ConstructType(written.Type) is { } source && IsBuiltIn(source, "Map")
                    && ConversionLattice.Between(source, expected, _analysis) is null
                    && ConversionLattice.StoredLands(source, expected, _analysis)
                    && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, source, _analysis) is not null), ByReference.Instance);
            try
            {
                Value(member.Object, env, expected);
                // A mixed branch can join at a different entry type; that receiver join is a real destination.
                if (projected is { Count: > 0 }
                    && _typed.TypeOf(member.Object) is { } joined)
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
            CallExpr call, TransitionHead head, BoundType generic, ImmutableDictionary<string, Symbol> env)
        {
            var parameters = generic.TypeArguments
                .Select(a => (BoundTypeIdentity.TypeParameter)a.Identity)
                .ToList();
            var (module, declaration) = (parameters[0].ModuleName, parameters[0].DeclarationName);
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            BoundType? Instance() => parameters.All(p => bindings.ContainsKey(p.Name))
                ? generic with { TypeArguments = [.. parameters.Select(p => bindings[p.Name][0])] }
                : null;

            AstNode? receiver = null;
            var refused = false;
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
                    && (known is null || !LandsPartByPart(argument) && !(argument is ConstructExpr map && OpenMap(map)))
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
                    if (item.Field is not null)
                        typer._typed.RecordFieldOwner(item.Field, instance);
                return;
            }
            // A sibling refusal is that pair's one diagnostic.
            if (refused) return;
            if (head.Expected?.EqualityValue is { } unpinned)
                typer._unpinnedRowValues.Add(unpinned);
            var missing = parameters.Where(p => !bindings.ContainsKey(p.Name)).Select(p => $"`{p.Name}`").ToList();
            var written = string.Join(" and ", missing);
            Hole(call,
                $"A verify row of union '{declaration}<{string.Join(", ", parameters.Select(p => p.Name))}>' cannot name "
                    + $"the instantiation it runs: nothing in `{TrulicExpressionFormatter.Format(call)}` pins {written}; "
                    + $"pass a value of {written} to a parameter typed by it"
                    + (receiver is null ? "" : ", or start from a state whose payload holds one"),
                DiagnosticCodes.GenericTypeArgumentsNotSpelled);
        }

        private List<BoundType?>? CallSlots(CallExpr call, BoundType? expected)
        {
            if (typer._transitionHeads.TryGetValue(call, out var transition))
                return call.Arguments.Select(a => transition.Slots.TryGetValue(a, out var slot) ? slot : null).ToList();
            if (call.Target is ItExpr && rowOwner is not null && _typed.SubjectReadByName(call.Target) is null)
            {
                var subjectSlots = call.Arguments.Select((_, i) => PositionalRowSlot(rowOwner, i)).ToList();
                Sources(call, i => subjectSlots[i] is var (_, name, kind)
                    ? Analysis.Binding.RowSlot.SourceIn(kind, name, $"function '{rowOwner.Name}'")
                    : null);
                return subjectSlots.Select(slot => slot?.Type is { } type ? _analysis.BindType(type) : null).ToList();
            }
            if (call.Target is QualifiedIdentifierExpr { Parts: ["List", "Repeat"] } && call.Arguments.Count == 2)
                return [Argument(expected, "List", 0, 1), _analysis.BuiltInType("Integer", call.Location)];
            if (ListBuilders.AddedTo(call) is { Receiver: var addedReceiver }
                && Argument(expected, "List", 0, 1) is { } addedElement
                && _typed.TypeOf(addedReceiver) is { } receiverType
                && _analysis.ResolveBaseType(expected!) is { } expectedBase
                && ConversionLattice.StoredLands(receiverType, expectedBase.Base, _analysis))
                return [addedElement];
            if (IntrinsicMember(call.Target) is var (member, receiver) && IntrinsicSlots(member, receiver, call) is { } intrinsic)
                return intrinsic;
            if (_typed.SymbolOf(call.Target) is Symbol.Variant { Owner: var caseOwner, Name: var caseName }
                && _analysis.VariantDomainOf(caseOwner, typer.InjectionScope)?.TypeCaseOf(caseName) is not null)
            {
                Sources(call, i => $"payload {i + 1} of {CalleeSpelled(call.Target, "variant")}");
                return [.. call.Arguments.Select(_ => _analysis.CaseTypeOf(caseOwner, caseName, typer.InjectionScope) is { } caseType
                    && !MentionsTypeParameter(caseType) ? caseType : null)];
            }
            // A variant's payload fields are the slots of its construction.
            if (_typed.SymbolOf(call.Target) is Symbol.Variant { Owner: var owner, Name: var variant }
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
                Sources(call, i => $"payload {i + 1} of {CalleeSpelled(call.Target, "variant")}");
                return slots;
            }
            if (_typed.SymbolOf(call.Target) is Symbol.Declaration declaration
                && typer.FunctionNamed(declaration.Module, declaration.Name) is { } callee)
            {
                Sources(call, i => i < callee.Params.Count ? $"parameter '{callee.Params[i].Name}' of {CalleeSpelled(call.Target, "function")}" : null);
                return callee.Params.Select(p => _analysis.BindTypeIn(p.Type, declaration.Module)).ToList();
            }
            var parameters = call.Target switch
            {
                MemberAccessExpr access => _analysis.ReceiverCallParameterSlots(access) is { Count: > 0 } withReceiver
                    ? withReceiver.Skip(1).ToList()
                    : null,
                _ => _analysis.CallParameterSlots(call.Target, _current?.Binders),
            };
            if (parameters is not null)
                Sources(call, i => i < parameters.Count && parameters[i] is { } p ? $"parameter '{p.Name}' of {CalleeSpelled(call.Target, "function")}" : null);
            return call.Target is MemberAccessExpr
                ? parameters?.Select(p => p is null ? null : _analysis.BindType(p.Type)).ToList()
                : _analysis.CallParameterTypes(call.Target, _current?.Binders)?.Select(type => type?.Bind(_analysis)).ToList();
        }

        private void Sources(CallExpr call, Func<int, string?> source)
        {
            for (var i = 0; i < call.Arguments.Count; i++)
                typer.Source(call.Arguments[i], source(i));
        }

        private void Assignment(AstNode assignment, ImmutableDictionary<string, Symbol> env, BoundType? owner)
        {
            switch (assignment)
            {
                case FieldAssignment field:
                {
                    if (field.Key is not null) Value(field.Key, env, null);
                    if (field.Path.Count > 0 && owner is not null)
                        typer.Source(field.Value, FieldSource(owner, field.Path));
                    Value(field.Value, env, field.Path.Count == 0 ? null : typer.PathSlot(owner, field.Path));
                    return;
                }
                case IndexedFieldAssignment indexed:
                {
                    var slot = owner;
                    foreach (var segment in indexed.Segments)
                    {
                        slot = slot is null ? null : _analysis.MemberTypeOf(slot, segment.FieldName);
                        if (segment.Index is null) continue;
                        // A map's key is a slot of the map's key type.
                        Value(segment.Index, env, Argument(slot, "Map", 0, 2));
                        slot = Argument(slot, "List", 0, 1) ?? Argument(slot, "Map", 1, 2);
                    }
                    if (owner is not null)
                        typer.Source(indexed.Value, $"field '{string.Join(".", indexed.Segments.Select(s => s.Index is null ? s.FieldName : s.FieldName + "[…]"))}' of '{owner.Name.Head}'");
                    Value(indexed.Value, env, slot);
                    return;
                }
                default:
                    Value(assignment, env, null);
                    return;
            }
        }

        private void Construct(ConstructExpr construct, ImmutableDictionary<string, Symbol> env, BoundType? type,
            Func<FieldAssignment, bool>? only = null)
        {
            var record = type ?? _analysis.ConstructType(construct.Type);
            if (only is null) _typed.RecordType(construct.Type, record);
            var builds = _analysis.IsRecord(record);
            var constructSlots = _analysis.ConstructFieldSlots(construct.Type);
            var fields = constructSlots?.Select(slot => slot.Field).ToList()
                ?? (!construct.Type.Name.Contains('.') && construct.Type.TypeArgs.Count == 0
                    && typer.VariantOf(construct.Type.Name, type) is Symbol.Variant { Owner: var owner, Name: var variant }
                    && owner.TypeArguments.Count == 0
                        ? _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant)
                        : null)
                ?? (construct.Type.Name.Contains('.') && type is { TypeArguments.Count: 0 } built
                    && _analysis.DeclarationOf(built)?.Declaration is UnionDecl or ErrorDecl
                        ? _analysis.VariantDomainOf(built, typer.InjectionScope)?.PayloadOf(construct.Type.Name.Split('.')[^1])
                        : null);
            BoundType? key = null, entry = null;
            if (Argument(type, "Map", 0, 2) is { } mapKey)
            {
                key = mapKey;
                entry = Argument(type, "Map", 1, 2);
            }
            foreach (var assignment in construct.Assignments.Where(only ?? (_ => true)))
            {
                if (assignment.Key is not null)
                {
                    Value(assignment.Key, env, key);
                    Value(assignment.Value, env, entry);
                    continue;
                }
                var name = assignment.Path.Count > 0 ? assignment.Path[0] : null;
                var slot = name is null || type is null ? null : _analysis.MemberTypeOf(type, name);
                if (slot is null && name is not null)
                    slot = constructSlots is not null
                        ? constructSlots.FirstOrDefault(f => f.Field.Name == name).Type?.Bind(_analysis)
                        : fields?.FirstOrDefault(f => f.Name == name) is { } declared ? _analysis.BindType(declared.Type) : null;
                if (assignment.Path.Count > 1 && (builds ? record : PayloadCase(construct, type)) is { } holder)
                {
                    typer._pathValues.Add(assignment.Value);
                    slot = typer.PathSlot(holder, assignment.Path);
                    typer.Source(assignment.Value, FieldSource(holder, assignment.Path));
                }
                else if (name is not null && type is not null)
                    typer.Source(assignment.Value, $"field '{name}' of '{type.Name.Head}'");
                Value(assignment.Value, env, slot);
            }
        }

        private BoundType? PayloadCase(ConstructExpr construct, BoundType? owner) =>
            owner is not null
            && _analysis.CaseTypeOf(owner, construct.Type.Name.Split('.')[^1], typer.InjectionScope)
                is { Identity: BoundTypeIdentity.Case } @case
                ? @case
                : null;

        private (string Name, BoundType? Receiver)? IntrinsicMember(AstNode target) => target switch
        {
            MemberAccessExpr member => (member.MemberName, _typed.TypeOf(member.Object)),
            QualifiedIdentifierExpr { Parts.Count: > 1 } path when _typed.SymbolOf(path) is Symbol.Member { Owner: { } owner } =>
                (path.Parts[^1], owner),
            // The receiver of a member read off a case or a built-in value, such as `Color.Red.Text.contains("R")`.
            QualifiedIdentifierExpr { Parts.Count: > 2 } path when _typed.SymbolOf(path) is Symbol.BuiltIn
                || _typed.SymbolOf(path) is Symbol.Member && _typed.PathPrefixCaseOf(path.Location) is not null =>
                (path.Parts[^1], typer.Reader.Synthesize(
                    new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
                    new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis)),
            QualifiedIdentifierExpr { Parts.Count: > 1 } path when _typed.SymbolOf(path) is Symbol.Member =>
                (path.Parts[^1], null),
            _ => null,
        };

        private List<BoundType?>? IntrinsicSlots(string member, BoundType? receiver, CallExpr call)
        {
            // A byte string's members count bytes (§10.1).
            if (receiver is not null
                && _analysis.ResolveBaseType(receiver)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: "Bytes" } }
                && BytesMembers.Of(member) is { Parameter: { } counted, Arity: var arity } && arity == call.Arguments.Count)
                return [_analysis.BuiltInType(counted, call.Location)];
            if (receiver is null
                || _analysis.ResolveBaseType(receiver)?.Base is not
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" } kind, TypeArguments: var arguments }
                || IntrinsicCallSignatures.ArgumentsOf(kind.Name, member) is not { Count: > 0 } slots)
                return null;
            var element = kind.Name == "List" && arguments.Count == 1 ? arguments[0] : null;
            var key = kind.Name == "Map" && arguments.Count == 2 ? arguments[0] : null;
            var value = kind.Name == "Map" && arguments.Count == 2 ? arguments[1] : null;
            return slots
                .Select(slot => IntrinsicCallSignatures.ArgumentSlot(slot, element, key, value, _analysis, call.Location))
                .ToList();
        }

        private BoundType? ReducedElement(BoundType? receiver, LambdaExpr combine)
        {
            if (receiver is not null
                && IntrinsicCallSignatures.CollectionOperation("reduce") is { } contract
                && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _analysis)?.Element is { } element)
                return element;
            return combine.Body is LambdaExpr next ? LambdaSiteType(next) : null;
        }

        private BoundType? LambdaSiteType(LambdaExpr lambda)
        {
            if (sites.Find(lambda.Body) is not { } site) return null;
            if (site.BoundTypes.TryGetValue(lambda.Parameter, out var bound)) return bound;
            return site.Types.TryGetValue(lambda.Parameter, out var declared) ? _analysis.BindType(declared) : null;
        }

        private void Lambda(LambdaExpr lambda, ImmutableDictionary<string, Symbol> env)
        {
            var parameter = _lambdaHints.TryGetValue(lambda, out var hint) && hint is not null ? hint : LambdaSiteType(lambda);
            // A callback over a value that has no type keeps a parameter that is not open.
            if (_untyped.Contains(lambda) && parameter is not null && !UnfinishedWithin(parameter))
                _untyped.Remove(lambda);
            else if (_untyped.Contains(lambda))
            {
                parameter = null;
                _followers.Add(lambda);
                _typed.RecordRefusedPatternBinder(lambda);
            }
            _typed.RecordLambdaParameter(lambda, parameter);
            if (parameter is null)
                Hole(lambda, _followers.Contains(lambda) ? null : $"the type of the lambda parameter `{lambda.Parameter}` cannot be inferred here");
            Value(lambda.Body, env.SetItem(lambda.Parameter, new Symbol.LambdaParam(lambda.Parameter, lambda)),
                _lambdaResults.TryGetValue(lambda, out var result) ? result : null);
        }

        private void Match(MatchExpr match, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            // A match inside a dead arm is dead as a whole; restore that state on the way out.
            var outerDead = _deadArm;
            typer._keepsOption.Add(match.Subject);
            var subject = Value(match.Subject, env, null);
            var form = HandlingOf(match);
            var errors = form is not null ? _analysis.BindTypeIn(form.Errors, form.ErrorsModule) : null;
            if (form is not null)
            {
                _typed.RecordHandling(match, form);
                if (subject is not null && errors is not null)
                    _typed.RecordType(match.Subject, _analysis.BuiltInType("Result", [subject, errors], match.Subject.Location));
            }
            var holeSlot = expected;
            var untyped = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var typedBodies = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var contexts = new List<(MatchArm Arm, HashSet<AstNode> Binders,
                ImmutableDictionary<string, Symbol> Env, BoundSite? Site, BoundType? Subject, int Start, int End)>();
            foreach (var arm in match.Arms.OrderBy(arm => HoleShaped(arm.Body)))
            {
                var binders = new HashSet<AstNode>(
                    HirReader.ArmBindingIdentifiers(arm.Pattern), ByReference.Instance);
                var armEnv = env;
                foreach (var binder in binders.OfType<IdentifierExpr>())
                {
                    armEnv = armEnv.SetItem(binder.Name, new Symbol.ArmBinder(binder.Name, binder));
                    _binderSubjects[binder] = match.Subject;
                }
                var bodySite = sites.Find(arm.Body) ?? (arm.Guard is null ? null : sites.Find(arm.Guard));
                _patternEnv = env;
                var armSubject = form is not null && errors is not null
                    && arm.Pattern is not IdentifierExpr { Name: "_" }
                    && !RejectionSites.IsValueArm(form, arm.Pattern, _analysis)
                        ? errors
                        : subject;
                var start = _holes.Count;
                Pattern(arm.Pattern, armSubject, binders, bodySite);
                contexts.Add((arm, binders, armEnv, bodySite, armSubject, start, _holes.Count));
            }
            var live = new HashSet<AstNode>(
                MatchArmSubsumption.LiveArmsDuringTyping(
                    match, MatchArmSubsumption.Decide(form, subject, _analysis), _typed)
                    .Select(entry => (AstNode)entry.Arm),
                ByReference.Instance);
            for (var i = contexts.Count - 1; i >= 0; i--)
            {
                var context = contexts[i];
                if (live.Contains(context.Arm)) continue;
                Retract(context.Start, context.End);
                _deadArm = true;
                _patternEnv = env;
                Pattern(context.Arm.Pattern, context.Subject, context.Binders, context.Site);
            }
            _deadArm = outerDead;
            foreach (var context in contexts)
            {
                var arm = context.Arm;
                if (expected is null && HoleShaped(arm.Body))
                    holeSlot ??= Results(match.Arms.Select(a => a.Body).Where(body => !HoleShaped(body)), match);
                if (arm.Guard is not null)
                    BooleanCondition(arm.Guard, Value(arm.Guard, context.Env, Boolean(arm.Guard)), "a `when` guard");
                var start = _holes.Count;
                if ((expected is null && HoleShaped(arm.Body)
                        ? EmptyResult(arm.Body, match, context.Env, holeSlot)
                        : Value(arm.Body, context.Env, expected)) is null)
                    untyped.Add((arm.Body, context.Env, start, _holes.Count));
                else
                    typedBodies.Add((arm.Body, context.Env, start, _holes.Count));
            }
            RetryAtJoin(untyped, match.Arms.Select(arm => arm.Body), match, expected);
            if (untyped.Count == 0)
                MapsAtJoin(typedBodies, match, expected);
        }

        private RejectionHandling? HandlingOf(MatchExpr match)
        {
            if (match.Subject is not (CallExpr or ItExpr))
                return null;
            var calleeDecl = match.Subject is CallExpr subjectCall
                ? _typed.SymbolOf(subjectCall.Target) as Symbol.Declaration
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

            if (match.Subject is not CallExpr call)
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
            List<(AstNode Result, ImmutableDictionary<string, Symbol> Env, int Start, int End)> results,
            AstNode branch, BoundType? expected)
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

        private static bool HoldsOpenMap(AstNode result) =>
            ResultFlow.Leaves(result).Any(leaf =>
                leaf is ConstructExpr construct && OpenMap(construct));

        private void RetryAtJoin(
            List<(AstNode Result, ImmutableDictionary<string, Symbol> Env, int Start, int End)> untyped,
            IEnumerable<AstNode> results, AstNode branch, BoundType? expected)
        {
            if (expected is not null || untyped.Count == 0 || Results(results, branch) is not { } joined)
                return;
            for (var i = untyped.Count - 1; i >= 0; i--)
                Retract(untyped[i].Start, untyped[i].End);
            foreach (var (result, resultEnv, _, _) in untyped)
                Value(result, resultEnv, joined);
        }

        private BoundType? EmptyResult(AstNode result, AstNode branch, ImmutableDictionary<string, Symbol> env, BoundType? known)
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

        private static bool LandsAtJoin(Func<AstNode, BoundType?>? judged, AstNode part) =>
            judged is not null && ResultFlow.Leaves(part).All(leaf => judged(leaf) is not null);

        private void Table(TableExpr table, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var outerDead = _deadArm;
            var columns = table.InputVars.Select(input => Value(input, env, null)).ToList();
            var holeSlot = expected;
            var untyped = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var typedResults = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var rows = new Dictionary<TableRow, (HashSet<AstNode> Binders, ImmutableDictionary<string, Symbol> Env, BoundSite? Site, int Start, int End)>(ByReference.Instance);
            foreach (var row in table.Rows)
            {
                var binders = new HashSet<AstNode>(ByReference.Instance);
                foreach (var pattern in row.Patterns)
                    foreach (var binder in HirReader.ArmBindingIdentifiers(pattern))
                        binders.Add(binder);
                var rowEnv = env;
                foreach (var binder in binders.OfType<IdentifierExpr>())
                    rowEnv = rowEnv.SetItem(binder.Name, new Symbol.ArmBinder(binder.Name, binder));
                var resultSite = sites.Find(row.Result);
                var patternsStart = _holes.Count;
                CellPatterns(row, binders, resultSite);
                rows[row] = (binders, rowEnv, resultSite, patternsStart, _holes.Count);
            }
            var live = new HashSet<AstNode>(
                MatchArmSubsumption.LiveRowsDuringTyping(table, columns, _analysis, _typed).Select(entry => (AstNode)entry.Row),
                ByReference.Instance);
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
                    holeSlot ??= Results(table.Rows.Select(r => r.Result).Where(result => !HoleShaped(result)), table);
                var rowEnv = rows[row].Env;
                var start = _holes.Count;
                if ((expected is null && HoleShaped(row.Result)
                        ? EmptyResult(row.Result, table, rowEnv, holeSlot)
                        : Value(row.Result, rowEnv, expected)) is null)
                    untyped.Add((row.Result, rowEnv, start, _holes.Count));
                else
                    typedResults.Add((row.Result, rowEnv, start, _holes.Count));
            }
            RetryAtJoin(untyped, table.Rows.Select(row => row.Result), table, expected);
            if (untyped.Count == 0)
                MapsAtJoin(typedResults, table, expected);

            void CellPatterns(TableRow row, HashSet<AstNode> binders, BoundSite? resultSite)
            {
                for (var i = 0; i < row.Patterns.Count; i++)
                {
                    _patternEnv = env;
                    Pattern(row.Patterns[i], i < columns.Count ? columns[i] : null, binders, resultSite);
                }
            }
        }

        private ImmutableDictionary<string, Symbol> _patternEnv = ImmutableDictionary<string, Symbol>.Empty;

        public void TransitionPattern(AstNode pattern, BoundType? subject)
        {
            var binders = new HashSet<AstNode>(HirReader.ArmBindingIdentifiers(pattern), ByReference.Instance);
            _patternEnv = ImmutableDictionary.Create<string, Symbol>(StringComparer.Ordinal);
            Pattern(pattern, subject, binders, null);
        }

        private bool _deadArm;

        private (CallExpr Call, IdentifierExpr Name)? _caseName;

        private (Symbol.Variant Case, BoundType? CaseType)? GenericTypeCaseHead(TypeRef written, BoundType? subject)
        {
            var parts = written.Name.Split('.');
            if (written.TypeArgs.Count == 0)
                return null;
            if (parts.Length > 1
                && (subject is null || _analysis.ResolveBaseType(subject) is not { } resolved
                    || !resolved.AliasPath.Append(resolved.Base).Any(step => NamesUnion(step, [.. parts.Take(parts.Length - 1)]))))
                return null;
            return TypeCaseHead(
                parts.Length == 1 ? written : new TypeRef(parts[^1], written.TypeArgs, written.Location) { End = written.End },
                subject);

            bool NamesUnion(BoundType step, string[] qualifier) =>
                qualifier.Length == 1 && string.Equals(step.Name.Head, qualifier[0], StringComparison.Ordinal)
                || _analysis.BindPatternQualifier(new ConstructExpr(written, [], written.Location)) is { } named
                   && (ModuleAnalysis.SameType(named, step)
                       || _analysis.ResolveBaseType(named)?.Base is { } namedBase && ModuleAnalysis.SameType(namedBase, step));
        }

        private (Symbol.Variant Case, BoundType? CaseType)? TypeCaseHead(TypeRef written, BoundType? subject)
        {
            var spelled = UnionCases.NameOf(written);
            var union = subject is null ? null : _analysis.ResolveBaseType(subject)?.Base;
            var domain = union is null ? null : _analysis.VariantDomainOf(union, typer.InjectionScope);
            var caseName = domain?.TypeCaseOf(spelled) is not null ? domain.CaseName(spelled) : null;
            var caseType = caseName is null ? null : _analysis.CaseTypeOf(union!, caseName, typer.InjectionScope);
            return caseName is not null
                && (string.Equals(caseName, spelled, StringComparison.Ordinal)
                    || caseType is not null && _analysis.BindType(written) is { } bound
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

        private void Pattern(AstNode pattern, BoundType? subject, ISet<AstNode> binders, BoundSite? bodySite)
        {
            _typed.RecordPatternSlot(pattern, subject);
            switch (pattern)
            {
                case BinaryExpr comparison when ComparisonPatterns.AsLeadingOperatorPattern(comparison) is { } leading:
                    var unsupported = ComparisonIsUnsupported(subject);
                    Operand(leading.Operand, unsupported ? null : subject);
                    _typed.RecordType(comparison, subject);
                    if (!_deadArm && unsupported)
                    {
                        var guardOperator = HirReader.Orders(subject!, _analysis)
                            ? comparison.Operator
                            : "==";
                        Hole(comparison, $"a comparison pattern orders numbers, and the subject is `{subject!.Name.Format()}`: "
                            + $"use a guard (`_ when … {guardOperator} …`) or a wildcard (`_`)",
                            DiagnosticCodes.LiteralPatternTypeMismatch);
                    }
                    return;
                case BinaryExpr or UnaryExpr:
                    Operand(pattern, subject);
                    return;
                case IdentifierExpr { Name: "_" }:
                    return;
                // A retired fact head `Case(x)` reads as `Case x`: the case, and `x` bound to its whole value.
                case CallExpr retired when RetiredFactBindings.WholeBinderOf(retired, _analysis) is { } name:
                {
                    Pattern(retired.Target, subject, binders, bodySite);
                    var held = CaseValueType(retired.Target, subject);
                    _typed.RecordSymbol(name, new Symbol.ArmBinder(name.Name, name));
                    _typed.RecordType(name, held);
                    _typed.RecordType(retired, subject);
                    if (held is null)
                        Hole(name, $"the type of `{name.Name}` cannot be inferred here");
                    return;
                }
                case BindingPattern binding:
                {
                    var outerName = _caseName;
                    _caseName = binding.Case is CallExpr named ? (named, binding.Name) : null;
                    Pattern(binding.Case, subject, binders, bodySite);
                    _caseName = outerName;
                    var held = CaseValueType(binding.Case, subject);
                    _typed.RecordSymbol(binding.Name, new Symbol.ArmBinder(binding.Name.Name, binding.Name));
                    _typed.RecordType(binding.Name, held);
                    _typed.RecordType(binding, subject);
                    if (held is null)
                        Hole(binding.Name, $"the type of `{binding.Name.Name}` cannot be inferred here");
                    return;
                }
                case IdentifierExpr binder when binders.Contains(binder):
                    _typed.RecordSymbol(binder, new Symbol.ArmBinder(binder.Name, binder));
                    var binderType = BinderType(binder.Name, bodySite) ?? subject;
                    // A binder over a subject that has no type has none where it is open.
                    var follows = (binderType is null || UnfinishedWithin(binderType))
                        && _binderSubjects.TryGetValue(binder, out var source) && _untyped.Contains(source);
                    if (follows)
                    {
                        binderType = null;
                        _untyped.Add(binder);
                        _typed.RecordRefusedPatternBinder(binder);
                    }
                    _typed.RecordType(binder, binderType);
                    if (binderType is null)
                        Hole(binder, follows ? null : $"the type of `{binder.Name}` cannot be inferred here");
                    return;
                case IdentifierExpr or QualifiedIdentifierExpr:
                    if (typer.ResolvePattern(pattern, subject) is { } symbol)
                    {
                        _typed.RecordSymbol(pattern, symbol);
                        _typed.RecordType(pattern, symbol is Symbol.Variant variant ? variant.Owner : subject);
                    }
                    else if (pattern is QualifiedIdentifierExpr unimported
                             && ImportSuggestions.UnimportedPatternHead(unimported, subjectKnown: subject is not null,
                                 namesAValue: binders.Any(b => b is IdentifierExpr { } id && id.Name == unimported.Parts[0])
                                     || _current is { } typedAt && (typedAt.Types.ContainsKey(unimported.Parts[0])
                                         || typedAt.BoundTypes.ContainsKey(unimported.Parts[0])),
                                 _analysis) is { } refusal)
                        Hole(pattern, refusal, DiagnosticCodes.UndefinedSymbol);
                    else if (pattern is not QualifiedIdentifierExpr holder
                             || _analysis.EnumReadThroughAHolder(holder.Parts, subject) is null
                                && _analysis.CaseMemberReadOf(holder.Parts)?.Lacks is null)
                        Hole(pattern, $"`{TrulicExpressionFormatter.Format(pattern)}` names nothing here");
                    return;
                case LiteralExpr literal:
                {
                    var literalType = LiteralType(literal, subject);
                    _typed.RecordType(literal, literalType);
                    if (literalType is null)
                        Hole(literal, $"the type of `{TrulicExpressionFormatter.Format(literal)}` cannot be inferred here");
                    else if (!_deadArm && ScalarMisfit(literalType, subject, literal))
                        Hole(literal, $"the pattern `{TrulicExpressionFormatter.Format(literal)}` is `{literalType.Name.Format()}`, "
                            + $"and the position it matches is `{subject!.Name.Format()}`, so it can never match",
                            DiagnosticCodes.LiteralPatternTypeMismatch);
                    else if (!_deadArm && NoLiteralSpells(subject) is { } remedy)
                        Hole(literal, $"the pattern `{TrulicExpressionFormatter.Format(literal)}` is `{literalType.Name.Format()}`, "
                            + $"and the position it matches is `{subject!.Name.Format()}`, "
                            + (IsAUnionOfTypes(subject)
                                ? "a union of types: a pattern matches one of its cases, not a value inside a case"
                                : "which no literal spells")
                            + $", so it can never match; {remedy}",
                            DiagnosticCodes.LiteralPatternTypeMismatch);
                    return;
                }
                case ListExpr:
                    Operand(pattern, subject);
                    return;
                case ItExpr or CallExpr { Target: ItExpr }:
                    NotAConstant(pattern);
                    return;
                case CallExpr { Target: IdentifierExpr callee } called
                    when _analysis.FunctionsByName.ContainsKey(callee.Name)
                         && typer.ResolvePattern(callee, subject) is Symbol.Declaration
                         || typer.ResolvePattern(callee, subject) is Symbol.BuiltIn { Name: not "Some" } builtIn
                         && SymbolTable.IsBuiltInTypeName(builtIn.Name, includeErrorTypes: false):
                {
                    var start = _holes.Count;
                    Value(called, _patternEnv, subject);
                    for (var i = start; i < _holes.Count; i++)
                        _followers.Add(_holes[i].Node);
                    Retract(start, _holes.Count);
                    NotAConstant(called);
                    return;
                }
                case NoneExpr:
                    _typed.RecordType(pattern, subject);
                    return;
                case CallExpr call:
                {
                    var head = call.Target is TypeCasePattern generic
                        ? TypeCaseHead(generic.Type, subject)?.Case
                        : typer.ResolvePattern(call.Target, subject);
                    if (head is not null) _typed.RecordSymbol(call.Target, head);
                    else Hole(call.Target, typer.UnboundHeadArgument(call.Target) ? null
                        : $"`{TrulicExpressionFormatter.Format(call.Target)}` names nothing here");
                    if (head is Symbol.Variant variant && typer.IsTypeCase(variant))
                    {
                        void Follow(AstNode node)
                        {
                            if (node is IdentifierExpr binder && binders.Contains(binder))
                            {
                                _typed.RecordSymbol(binder, new Symbol.ArmBinder(binder.Name, binder));
                                _typed.RecordRefusedPatternBinder(binder);
                            }
                            _followers.Add(node);
                            foreach (var child in AstWalk.Children(node))
                                Follow(child);
                        }
                        if (call.Arguments is [IdentifierExpr named] && binders.Contains(named)
                            && _analysis.CaseTypeOf(variant.Owner, variant.Name, typer.InjectionScope) is { } held)
                        {
                            _typed.RecordPatternSlot(named, held);
                            _typed.RecordSymbol(named, new Symbol.ArmBinder(named.Name, named));
                            _typed.RecordType(named, held);
                        }
                        else
                            foreach (var argument in call.Arguments)
                                Follow(argument);
                        Hole(call, PositionalTypeCaseMessage(call, variant), DiagnosticCodes.PositionalVariantArity);
                        _ownCauses.Add(call);
                        _typed.RecordType(call, subject);
                        return;
                    }
                    var payload = PayloadTypes(call, head, subject);
                    var argumentsStart = _holes.Count;
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        var field = payload is not null && i < payload.Count ? payload[i] : null;
                        if (field is not null && call.Arguments[i] is IdentifierExpr binder && binders.Contains(binder))
                        {
                            _typed.RecordPatternSlot(binder, field);
                            _typed.RecordSymbol(binder, new Symbol.ArmBinder(binder.Name, binder));
                            _typed.RecordType(binder, field);
                        }
                        else Pattern(call.Arguments[i], field, binders, bodySite);
                    }
                    if (head is null)
                        for (var i = argumentsStart; i < _holes.Count; i++)
                        {
                            if (_holes[i].Node is IdentifierExpr refused && binders.Contains(refused))
                                _typed.RecordRefusedPatternBinder(refused);
                            _followers.Add(_holes[i].Node);
                            _holes[i] = _holes[i] with { Message = null };
                        }
                    _typed.RecordType(call, subject);
                    return;
                }
                case SomeExpr some:
                    Pattern(some.Value, OptionPayload(subject), binders, bodySite);
                    _typed.RecordType(some, subject);
                    return;
                case ConstructExpr construct:
                {
                    var genericCase = construct.Type.TypeArgs.Count > 0
                        ? GenericTypeCaseHead(construct.Type, subject)?.Case
                        : null;
                    var asVariant = genericCase is not null
                        || construct.Type.TypeArgs.Count > 0 && !construct.Type.Name.Contains('.')
                        ? genericCase
                        : typer.ResolvePattern(
                            construct.Type.Name.Contains('.')
                                ? new QualifiedIdentifierExpr(construct.Type.Name.Split('.'), construct.Type.Location)
                                : new IdentifierExpr(construct.Type.Name, construct.Type.Location),
                            subject) as Symbol.Variant;
                    var variantHead = _analysis.ConstructType(construct.Type) is null
                        || asVariant is not null && subject is not null
                           && _analysis.VariantDomainOf(subject, typer.InjectionScope)?.Declares(asVariant.Name) == true
                           && ModuleAnalysis.SameType(asVariant.Owner, _analysis.ResolveBaseType(subject)?.Base ?? subject)
                        ? asVariant
                        : null;
                    var typeCase = variantHead is not null && typer.IsTypeCase(variantHead)
                        ? _analysis.CaseTypeOf(variantHead.Owner, variantHead.Name, typer.InjectionScope)
                        : null;
                    var writtenOwner = _analysis.ConstructType(construct.Type);
                    var subjectBase = subject is null ? null : _analysis.ResolveBaseType(subject)?.Base;
                    var writtenBase = writtenOwner is null ? null : _analysis.ResolveBaseType(writtenOwner)?.Base;
                    var closedAggregate = typeCase is null && variantHead is null
                        && subject is not null
                        && writtenOwner is not null
                        && construct.Type.TypeArgs.Count == 0
                        && subjectBase is not null
                        && writtenBase is not null
                        && subjectBase.Identity == writtenBase.Identity
                        && _analysis.DeclarationOf(subjectBase)?.Declaration is ShapeDecl or EntityDecl
                        && (_analysis.DeclarationOf(writtenOwner)?.Declaration is ShapeDecl or EntityDecl
                            || ModuleAnalysis.SameType(writtenBase, subjectBase))
                            ? subject
                            : null;
                    var owner = typeCase ?? variantHead?.Owner ?? closedAggregate ?? writtenOwner ?? subject;
                    var headMisfit = !_deadArm && variantHead is null
                        && HeadMisfit(
                            owner, subject, ScalarMemberPatterns.IsScalar(construct.Type.Name));
                    var fieldsStart = _holes.Count;
                    var fields = typeCase is not null
                        ? _analysis.ResolvedDeclarationOf(typeCase)?.Declaration switch
                        {
                            ShapeDecl shape => shape.Fields,
                            EntityDecl entity => entity.Fields,
                            _ => [],
                        }
                        : variantHead is not null
                        ? _analysis.VariantDomainOf(variantHead.Owner, typer.InjectionScope)?.PayloadOf(variantHead.Name)
                        : _analysis.ConstructFields(construct.Type);
                    var scalar = typeCase is null && variantHead is null
                        ? ScalarMemberPatterns.ScalarOf(owner, _analysis)
                        : null;
                    var scalarResolution = scalar is not null && subject is not null
                        ? _analysis.ResolveBaseType(subject)
                        : null;
                    // A destructure with no head is typed as its position.
                    var scalarHeadFits = scalarResolution is not null
                        && (construct is { Bare: true, Type.Name.Length: 0 }
                            || writtenOwner is not null
                            && scalarResolution.AliasPath.Any(step =>
                                ModuleAnalysis.SameType(step, writtenOwner)));
                    foreach (var assignment in construct.Assignments)
                    {
                        var name = assignment.Path.Count > 0 ? assignment.Path[0] : null;
                        var slot = name is null ? null
                            : scalar is not null
                                ? ScalarMemberPatterns.Reads(scalar, name)
                                    ? ScalarMemberPatterns.MemberTypeOf(owner!, name, assignment.Location, _analysis)
                                    : null
                            : typeCase is null && variantHead is null && owner is not null
                                && _analysis.DeclarationOf(
                                    _analysis.ResolveBaseType(owner)?.Base ?? owner)?.Declaration
                                    is ShapeDecl or EntityDecl
                                ? _analysis.MemberTypeOf(owner, name)
                            : typeCase is not null
                                ? _analysis.MemberTypeOf(_analysis.ResolveBaseType(typeCase)?.Base ?? typeCase, name)
                            : fields?.FirstOrDefault(f => f.Name == name) is { } field
                                ? _analysis.BindType(field.Type) is { } fieldType && owner is not null
                                    ? _analysis.Instantiated(fieldType, owner)
                                    : _analysis.BindType(field.Type)
                            : owner is null ? null : _analysis.MemberTypeOf(owner, name);
                        var undeclared = slot is null && name is not null && owner is not null;
                        var start = _holes.Count;
                        if (slot is not null && owner is not null && _analysis.GenericUnionOf(owner) is not null
                            && assignment.Value is IdentifierExpr binder && binders.Contains(binder))
                        {
                            _typed.RecordPatternSlot(binder, slot);
                            _typed.RecordSymbol(binder, new Symbol.ArmBinder(binder.Name, binder));
                            _typed.RecordType(binder, slot);
                        }
                        else
                            Pattern(assignment.Value, slot, binders, bodySite);
                        if (undeclared)
                        {
                            for (var i = start; i < _holes.Count; i++)
                                _followers.Add(_holes[i].Node);
                            Retract(start, _holes.Count);
                            if (scalar is not null)
                                Hole(assignment, ScalarMemberPatterns.Refusal(scalar, name!),
                                    ScalarMemberPatterns.TakesArguments(scalar, name!)
                                        ? DiagnosticCodes.IntrinsicCallTypeMismatch
                                        : DiagnosticCodes.UndeclaredMember);
                            else
                                Hole(assignment, CasesFieldRefusal(owner!, name!)
                                    ?? $"`{owner!.Name.Head}` declares no field `{name}` to match",
                                    DiagnosticCodes.UndeclaredMember);
                        }
                    }
                    if (headMisfit)
                    {
                        for (var i = fieldsStart; i < _holes.Count; i++)
                            _followers.Add(_holes[i].Node);
                        Retract(fieldsStart, _holes.Count);
                        Hole(construct.Type, HeadMisfitMessage(construct.Type, owner!, subject!),
                            DiagnosticCodes.DeclaredTypeMismatch);
                    }
                    else if (scalar is not null && !scalarHeadFits && subject is not null)
                    {
                        if (!_deadArm)
                            Hole(construct.Type, $"the arm head `{construct.Type.Format()}` is not the subject's type "
                                + $"`{subject.Name.Format()}`, so it can never match",
                                DiagnosticCodes.DeclaredTypeMismatch);
                    }
                    else if (scalar is not null && scalarResolution is not null)
                    {
                        _typed.RecordScalarPattern(construct,
                            new BoundFacts.ScalarPatternMeaning(
                                scalarResolution.Base, subject!, scalarResolution.AliasPath));
                    }
                    if (typeCase is not null)
                        _typed.RecordSymbol(construct.Type, variantHead!);
                    _typed.RecordType(construct.Type, owner);
                    _typed.RecordType(construct, typeCase is not null ? variantHead!.Owner : owner);
                    return;
                }
                case TypeCasePattern typeCasePattern:
                {
                    if (TypeCaseHead(typeCasePattern.Type, subject) is { } named)
                    {
                        _typed.RecordSymbol(typeCasePattern, named.Case);
                        _typed.RecordType(typeCasePattern, named.Case.Owner);
                        _typed.RecordType(typeCasePattern.Type, named.CaseType);
                    }
                    else
                        Hole(typeCasePattern, subject is null ? null
                            : $"`{UnionCases.NameOf(typeCasePattern.Type)}` is no case of `{subject.Name.Format()}`, so the arm can never match",
                            DiagnosticCodes.UnknownVariantPattern);
                    return;
                }
                default:
                    foreach (var child in AstWalk.Children(pattern))
                        Pattern(child, subject, binders, bodySite);
                    _typed.RecordType(pattern, subject);
                    return;
            }
        }

        private (string Code, string Message)? SiblingSlotMisfit(BoundType type, BoundType slot, AstNode node,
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
                $"`{TrulicExpressionFormatter.Format(node)}` cannot land at `{targetName}`: sibling aliases "
                + $"`{sourceAlias}` and `{targetAlias}` never coerce to each other");
        }

        private static bool LandsPartByPart(AstNode node) =>
            node is SomeExpr or IfExpr or MatchExpr or TableExpr or Block || ListBuilders.Builds(node);

        private string? ContainerSlotMisfit(BoundType type, BoundType slot, AstNode node)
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

        private (string Code, string Message)? ScalarSlotMisfit(BoundType type, BoundType slot, AstNode node)
        {
            if (type.TypeArguments.Count > 0 || slot.TypeArguments.Count > 0
                || _analysis.ResolveBaseType(type)?.Base is not { Identity: BoundTypeIdentity.BuiltIn value, TypeArguments.Count: 0 } valueBase
                || _analysis.ResolveBaseType(slot)?.Base is not { Identity: BoundTypeIdentity.BuiltIn held, TypeArguments.Count: 0 } slotBase)
                return null;
            var numeric = ConversionLattice.IsNumeric(value.Name);
            var numericSlot = ConversionLattice.IsNumeric(held.Name);
            var rowChecksScalarPair = IsScalar(value.Name) && IsScalar(held.Name);
            if (!rowChecksScalarPair && !((numeric || value.Name == "Boolean")
                    && ConversionLattice.Governs(value.Name, held.Name)))
                return null;
            if (typer._rowComparisons.Contains(node)
                && (ReferenceEquals(node, typer._root)
                    ? !rowChecksScalarPair || numeric && numericSlot
                    : numeric && !rowChecksScalarPair))
                return null;
            if (rowChecksScalarPair && typer._rowSlots.Contains(node) && !(numeric && numericSlot))
                return null;
            var spelled = TrulicExpressionFormatter.Format(node);
            if (ConversionLattice.Between(valueBase, slotBase, _analysis) is not null)
            {
                return _analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl }
                    && _analysis.DeclarationOf(slot) is { Declaration: TypeAliasDecl }
                    && ConversionLattice.Between(type, slot, _analysis) is null
                    ? (DiagnosticCodes.DeclaredTypeMismatch,
                        $"`{spelled}` is `{type.Name.Format()}`, and this slot is `{slot.Name.Format()}`: "
                        + "an alias converts to its base, never to another alias")
                    : null;
            }
            return value.Name == "Decimal" && held.Name == "Integer"
                ? (DiagnosticCodes.DivisionResultRequiresExactConversion,
                    $"`{spelled}` is `Decimal`, and this slot is `{slot.Name.Format()}`, a whole number; "
                    + "use `.toIntegerExact()` after selecting any required rounding grid")
                : (DiagnosticCodes.ScalarSlotTypeMismatch,
                    $"`{spelled}` is `{type.Name.Format()}`, and this slot is `{slot.Name.Format()}`, which it does not convert to"
                    + (numeric && numericSlot
                        ? ": " + TypeProse.Remedy(value.Name, held.Name) : ""));
        }

        private (string Code, string Message)? PayloadSlotMisfit(BoundType type, BoundType slot, AstNode node)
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
                        lead + "one is a declared type and the other is built in, and neither converts to the other. "
                        + $"Pass a value of type `{slot.Name.Format()}`.");
            if (_analysis.ResolveBaseType(type)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Set" }, TypeArguments.Count: > 0 } valueContainer
                && _analysis.ResolveBaseType(slot)?.Base is { TypeArguments.Count: > 0 } slotContainer
                && valueContainer.Identity == slotContainer.Identity)
                return (DiagnosticCodes.GenericTypeArgumentMismatch,
                    lead + "its type arguments do not permit this stored container landing. "
                    + $"Pass a value of type `{slot.Name.Format()}`.");
            return null;
        }

        private (string Code, string Message)? DeclaredSlotMisfit(BoundType type, BoundType slot, AstNode node)
        {
            if (_typed.IsOperand(node) || typer._equalityComparisons.Contains(node) || typer._rejectionTargets.Contains(node)
                || node is SomeExpr or IfExpr or MatchExpr or TableExpr or Block || ListBuilders.Builds(node)
                || ConversionLattice.Between(type, slot, _analysis) is not null
                || ConversionLattice.Judge(type, slot, _analysis) is not { } mismatch)
                return null;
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

        private bool ScalarMisfit(BoundType literal, BoundType? subject, AstNode node) =>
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
                || _analysis.DeclarationOf(position)?.Declaration is UnionDecl or EnumDecl or ErrorDecl;
            if (cases)
                return $"match a case of `{subject.Name.Format()}`, or {Wildcard}";
            return position.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" } ? Wildcard : null;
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
                UnionDecl => "a union",
                ErrorDecl => "an error",
                EnumDecl => "an enum",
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

        private string HeadMisfitMessage(TypeRef written, BoundType head, BoundType position)
        {
            var spelled = written.Format();
            var at = position.Name.Format();
            if (string.Equals(spelled, at, StringComparison.Ordinal))
                (spelled, at) = TypeProse.Spellings(head, position);
            if (_analysis.ResolveBaseType(head)?.Base is not { } headBase
                || _analysis.DeclarationOf(headBase) is not { Declaration: ShapeDecl or EntityDecl })
                return $"the arm head `{spelled}` is not the subject's type `{at}`, so it can never match";
            if (_analysis.DeclarationOf(_analysis.ResolveBaseType(position)?.Base ?? position) is { Declaration: ShapeDecl or EntityDecl })
                return $"the arm head `{spelled}` is not the type of the position it matches, `{at}`, so it can never match; {Wildcard}";
            return $"the arm head `{spelled}` names a record, and the position it matches is `{at}`, "
                + $"which is not a record, so it can never match; {Wildcard}";
        }

        private string PositionalTypeCaseMessage(CallExpr call, Symbol.Variant variant)
        {
            var head = call.Target is TypeCasePattern generic
                ? UnionCases.NameOf(generic.Type)
                : TrulicExpressionFormatter.Format(call.Target);
            var name = (_caseName is { } written && ReferenceEquals(written.Call, call) ? written.Name.Name : null)
                ?? (call.Arguments is [IdentifierExpr { Name: [>= 'a' and <= 'z', ..] } binder]
                    ? binder.Name
                    : char.ToLowerInvariant(variant.Name[0]).ToString());
            var record = _analysis.CaseTypeOf(variant.Owner, variant.Name, typer.InjectionScope) is { } caseType
                && _analysis.DeclarationOf(_analysis.ResolveBaseType(caseType)?.Base ?? caseType)
                    is { Declaration: ShapeDecl or EntityDecl };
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
            if (_analysis.DeclarationOf(headBase) is not { Declaration: ShapeDecl or EntityDecl })
                return false;
            return _analysis.DeclarationOf(subjectBase) is { Declaration: ShapeDecl or EntityDecl }
                ? !ModuleAnalysis.SameType(headBase, subjectBase)
                : subjectBase.Identity is BoundTypeIdentity.BuiltIn;
        }

        private void Operand(AstNode operand, BoundType? subject)
        {
            var start = _holes.Count;
            Value(operand, _patternEnv, subject);
            if (NotConstant(operand) is not { } part)
                return;
            if (part is ItExpr or CallExpr { Target: ItExpr })
                for (var i = _holes.Count - 1; i >= start; i--)
                    if (ReferenceEquals(_holes[i].Node, part) || Beneath(part, _holes[i].Node))
                    {
                        _followers.Add(_holes[i].Node);
                        Retract(i, i + 1);
                    }
            NotAConstant(part);

            static bool Beneath(AstNode holder, AstNode node) =>
                AstWalk.Children(holder).Any(child => ReferenceEquals(child, node) || Beneath(child, node));
        }

        private void NotAConstant(AstNode part)
        {
            if (!_deadArm)
                Hole(part, $"a pattern compares with a constant, and `{TrulicExpressionFormatter.Format(part)}` is not one",
                    DiagnosticCodes.PatternOperandNotConstant);
        }

        private AstNode? NotConstant(AstNode node) => node switch
        {
            LiteralExpr => null,
            UnaryExpr unary => NotConstant(unary.Operand),
            BinaryExpr binary => NotConstant(binary.Left) ?? NotConstant(binary.Right),
            IdentifierExpr or QualifiedIdentifierExpr when _typed.SymbolOf(node) is Symbol.Variant => null,
            // A list is no constant; name the element that is not one either.
            ListExpr list => list.Elements.Select(NotConstant).FirstOrDefault(part => part is not null) ?? list,
            _ => node,
        };

        private BoundType? CaseValueType(AstNode matched, BoundType? subject)
        {
            switch (matched)
            {
                case IdentifierExpr { Name: "_" } or SomeExpr or NoneExpr or ConstructExpr { Bare: true }:
                    return subject;
                case ConstructExpr { Type: { TypeArgs.Count: > 0 } generic }
                    when GenericTypeCaseHead(generic, subject) is { } named:
                    return named.CaseType ?? named.Case.Owner;
            }
            var head = matched switch
            {
                CallExpr call => call.Target,
                ConstructExpr construct => construct.Type.Name.Contains('.')
                    ? new QualifiedIdentifierExpr(construct.Type.Name.Split('.'), construct.Type.Location)
                    : new IdentifierExpr(construct.Type.Name, construct.Type.Location),
                _ => matched,
            };
            var symbol = _typed.SymbolOf(head) ?? typer.ResolvePattern(head, subject);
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

        private List<BoundType?>? PayloadTypes(CallExpr call, Symbol? head, BoundType? subject)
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

        private BoundType? LiteralType(LiteralExpr literal, BoundType? subject)
        {
            if (subject is not null
                && _analysis.ResolveBaseType(subject)?.Base.Name.Head is { } baseName
                && HirReader.LiteralSpellsBase(literal, baseName))
                return subject;
            return typer.Reader.Synthesize(
                literal, new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis);
        }

        private BoundType? ConstantType(AstNode node) =>
            node is LiteralExpr { Kind: not LiteralKind.None } literal ? LiteralType(literal, null) : null;

        private BoundType Boolean(AstNode at) => _analysis.BuiltInType("Boolean", at.Location);

        private BoundType Condition(AstNode node, string clause)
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
        AstNode name, ImmutableDictionary<string, Symbol> env, BoundSite? site, BoundType? expected)
    {
        switch (name)
        {
            case IdentifierExpr id:
                if (env.TryGetValue(id.Name, out var bound))
                    return SubjectMemberReading(id.Name, bound, expected) is { Variant: { } slotCase, Fits: false }
                        ? slotCase
                        : bound;
                if (site is { } here && here.Binders.Contains(id.Name)) return new Symbol.Parameter(id.Name);
                if (VariantOf(id.Name, expected) is { } variant) return variant;
                return DeclarationNamed(id.Name);
            case QualifiedIdentifierExpr path:
                return Spelled(path, OwnerQualifiedVariant(path, expected)
                    ?? SlotVariant(path.Parts, ValueHead(path.Parts, env, site) ? null : expected)
                    ?? ColorColorStatic(path.Parts, site) ?? GuardedRead(path, ResolvePath(path.Parts, env, site), env, site));
            default:
                return null;
        }
    }

    private Symbol? ResolveCallee(
        AstNode target, ImmutableDictionary<string, Symbol> env, BoundSite? site, BoundType? expected) =>
        target switch
        {
            IdentifierExpr { Name: "Some" } => new Symbol.BuiltIn("Some"),
            IdentifierExpr id when env.TryGetValue(id.Name, out var bound) => bound,
            IdentifierExpr id when expected is not null && _targetCalls.TryGetValue(id, out var targetCall)
                && TransitionTargets.ConstructsState(
                    targetCall, name => SlotState(name, expected) is not null,
                    _moduleQualifiers ??= ImportBindings.ModuleQualifiers(_module)) =>
                SlotState(id.Name, expected),
            IdentifierExpr id when expected is not null && FunctionSymbol(id.Name) is null
                && VariantOf(id.Name, expected) is Symbol.Variant slotted && !IsTypeCase(slotted) => slotted,
            IdentifierExpr id => FunctionSymbol(id.Name) ?? DeclarationNamed(id.Name) ?? VariantOf(id.Name, null),
            QualifiedIdentifierExpr path => AtSubjectInstance(Spelled(path, OwnerQualifiedVariant(path, expected)
                ?? SlotVariant(path.Parts, ValueHead(path.Parts, env, site) ? null : expected)
                ?? ColorColorStatic(path.Parts, site)
                ?? CaseReceiver(path, GuardedRead(path, ResolvePath(path.Parts, env, site), env, site), env, site)),
                ValueHead(path.Parts, env, site) ? null : expected)
                ?? HiddenQualifiedFunction(path.Parts),
            _ => null,
        };

    private Symbol? Spelled(QualifiedIdentifierExpr path, Symbol? symbol)
    {
        if (path.HeadTypeArguments.Count == 0) return symbol;
        if (symbol is not Symbol.Variant variant
            || _analysis.GenericUnionOf(variant.Owner) is not { } generic
            || generic.Parameters.Count != path.HeadTypeArguments.Count
            || _analysis.BindType(new TypeRef(
                    string.Join(".", path.Parts.Take(path.Parts.Count - 1)), path.HeadTypeArguments, path.Location))
                is not { } spelled
            || _analysis.ResolveBaseType(spelled)?.Base is not { } instance
            || instance.Identity != (_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner).Identity)
            return null;
        return new Symbol.Variant(instance, variant.Name);
    }

    private bool UnboundHeadArgument(AstNode node) =>
        node is QualifiedIdentifierExpr path && path.HeadTypeArguments.Any(argument => _analysis.BindType(argument) is null);

    private static bool ValueHead(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env, BoundSite? site) =>
        env.ContainsKey(parts[0]) || site is { } here
            && (here.Types.ContainsKey(parts[0]) || here.BoundTypes.ContainsKey(parts[0]) || here.Binders.Contains(parts[0]));

    private Symbol? ResolvePattern(AstNode pattern, BoundType? subject) =>
        pattern switch
        {
            IdentifierExpr { Name: "Some" } => new Symbol.BuiltIn("Some"),
            IdentifierExpr id => VariantOf(id.Name, subject) ?? DeclarationNamed(id.Name),
            QualifiedIdentifierExpr path => AtSubjectInstance(Spelled(path, OwnerQualifiedVariant(path, subject)
                ?? SlotVariant(path.Parts, subject) ?? RejectionHolderInAPattern(path)
                ?? ResolvePath(path.Parts, ImmutableDictionary<string, Symbol>.Empty, null)), subject),
            _ => null,
        };

    private Symbol.Member? RejectionHolderInAPattern(QualifiedIdentifierExpr path) =>
        path.Parts.Count >= 3
        && string.Equals(path.Parts[^2], "Variants", StringComparison.Ordinal)
        && _analysis.ConstructType(TypeRef.Simple(string.Join(".", path.Parts.Take(path.Parts.Count - 2)))) is { } owner
        && _analysis.DeclaresInlineRejection(owner, path.Parts[^1])
            ? new Symbol.Member(null, path.Parts[^1])
            : null;

    private Symbol? AtSubjectInstance(Symbol? symbol, BoundType? subject) =>
        symbol is Symbol.Variant { Owner.TypeArguments.Count: 0 } variant
        && subject is not null
        && _analysis.ResolveBaseType(subject)?.Base is { TypeArguments.Count: > 0 } instance
        && _analysis.GenericUnionOf(instance) is not null
        && instance.Identity == (_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner).Identity
            ? new Symbol.Variant(instance, variant.Name)
            : symbol;

    private Symbol.Variant? OwnerQualifiedVariant(QualifiedIdentifierExpr path, BoundType? slot)
    {
        var parts = path.Parts;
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
        var here = parts.Count == 2 ? _analysis.BindType(TypeRef.Simple(parts[0])) : null;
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
        Symbol.LambdaParam parameter => _typed.TryGetLambdaParameter(parameter.Lambda, out var type) ? type : null,
        _ => null,
    };

    private (string? Message, int? Lacks)? CaseMemberRefusal(QualifiedIdentifierExpr path)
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

    private (string? Message, int? Lacks)? InlineRejectionMemberRefusal(QualifiedIdentifierExpr path)
    {
        for (var index = 1; index + 1 < path.Parts.Count; index++)
        {
            if (_analysis.ConstructType(TypeRef.Simple(string.Join(".", path.Parts.Take(index)))) is not { } owner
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
        QualifiedIdentifierExpr path, Symbol? read, ImmutableDictionary<string, Symbol> env, BoundSite? site)
    {
        if (read is not Symbol.Member { Owner: null, ExampleOwner: null } member
            || path.Parts.Count < 3
            || ResolvePath([.. path.Parts.Take(path.Parts.Count - 1)], env, site) is not Symbol.Variant { Owner: var owner }
            || _analysis.ResolveBaseType(owner)?.Base is not { } taken
            || FunctionSymbol(path.Parts[^1]) is not { } declaration
            || NamesAHiddenFunction(declaration)
            || FunctionNamed(declaration.Module, declaration.Name) is not { Params.Count: > 0 } function
            || _analysis.BindTypeIn(function.Params[0].Type, declaration.Module) is not { } first
            || _analysis.ResolveBaseType(first)?.Base is not { } slot
            || !ModuleAnalysis.SameType(slot, taken))
            return read;
        return member with { Owner = owner };
    }

    private bool ReadsThroughAGuard(QualifiedIdentifierExpr path) =>
        _guardedPaths is not null
        && _guardedPaths.TryGetValue(path.Location, out var guarded)
        && guarded.PartCount == path.Parts.Count;

    /// <summary>The member <paramref name="read"/> a dotted value path reads, through the value an option prefix holds
    /// where a presence test proves that prefix holds one, as in <c>N == None || N.Length &gt; 0</c>.</summary>
    private Symbol? GuardedRead(
        QualifiedIdentifierExpr path, Symbol? read, ImmutableDictionary<string, Symbol> env, BoundSite? site)
    {
        if (read is not Symbol.Member { Owner: not null, ExampleOwner: null } member
            || _guardedPaths is null
            || !_guardedPaths.TryGetValue(path.Location, out var guarded)
            || guarded.PartCount != path.Parts.Count
            || !ValueHead(path.Parts, env, site))
            return read;
        var head = path.Parts[0];
        var owner = (site is { } at
                ? Reader.Synthesize(new IdentifierExpr(head, new SourceLocation(0, 0)), at.Scope, at.Types, at.BoundTypes, _analysis, at.Binders)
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
            && Reader.Synthesize(
                new QualifiedIdentifierExpr([parts[0], parts[1]], new SourceLocation(0, 0)),
                new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis) is { } staticValue)
        {
            var reached = staticValue;
            for (var i = 2; i < parts.Count - 1 && reached is not null; i++)
                reached = _analysis.MemberTypeOf(reached, parts[i]);
            reached ??= Reader.Synthesize(
                new QualifiedIdentifierExpr([.. parts.Take(parts.Count - 1)], new SourceLocation(0, 0)),
                new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis);
            return new Symbol.Member(reached, parts[^1]);
        }
        if (env.ContainsKey(head) || site is { } here && here.Binders.Contains(head))
        {
            var owner = site is { } at
                ? Reader.Synthesize(
                    parts.Count == 2
                        ? new IdentifierExpr(head, new SourceLocation(0, 0))
                        : new QualifiedIdentifierExpr([.. parts.Take(parts.Count - 1)], new SourceLocation(0, 0)),
                    at.Scope, at.Types, at.BoundTypes, _analysis, at.Binders)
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
            && _analysis.ConstructType(TypeRef.Simple(head)) is null
            && _analysis.ReachedExampleType(head, parts[1]) is { } rooted)
        {
            if (parts.Count == 2) return new Symbol.Example(rooted, last);
            BoundType? read = rooted;
            for (var i = 2; i < parts.Count - 1 && read is not null; i++)
                read = _analysis.MemberTypeOf(read, parts[i]);
            return new Symbol.Member(read, last) { ExampleOwner = rooted };
        }
        if (QualifiedFunctions.TryGetValue(string.Join(".", parts), out var qualifiedFunction))
            return qualifiedFunction is null ? null : new Symbol.Declaration(qualifiedFunction, last);
        if ((_analysis.ConstructType(TypeRef.Simple(prefix)) ?? _analysis.ImportQualifiedType(TypeRef.Simple(prefix))) is { } ownerType
            && _analysis.VariantDomainOf(ownerType, InjectionScope) is { } domain
            && domain.Declares(last))
            return new Symbol.Variant(ownerType, last);
        if (_analysis.CallReturnTypeRef(new QualifiedIdentifierExpr(parts, new SourceLocation(0, 0))) is not null
            || _analysis.DeclaredCallParameters(new QualifiedIdentifierExpr(parts, new SourceLocation(0, 0))) is not null)
            return new Symbol.Declaration(prefix, last);
        if (_analysis.ConstructType(TypeRef.Simple(string.Join(".", parts))) is { } qualifiedType)
            return TypeSymbol(qualifiedType, last);
        if (SymbolTable.IsBuiltInTypeName(head, includeErrorTypes: true))
            return new Symbol.BuiltIn(string.Join(".", parts));
        if (Capabilities.Resolve(string.Join(".", parts)) is { } capability)
            return new Symbol.Capability(capability);
        if (parts.Count >= 2 && _analysis.ConstructType(TypeRef.Simple(prefix)) is { } segmentOwner)
            return _analysis.DeclaresInlineRejection(segmentOwner, last) ? new Symbol.Member(null, last) : null;
        if (parts.Count >= 2 && ResolvePath([.. parts.Take(parts.Count - 1)], env, site) is not null)
            return new Symbol.Member(null, last);
        return null;
    }

    private Dictionary<string, List<(string Module, FunctionDecl Function)>>? _functions;

    private Dictionary<string, List<(string Module, FunctionDecl Function)>> Functions
    {
        get
        {
            if (_functions is not null) return _functions;
            _functions = new Dictionary<string, List<(string, FunctionDecl)>>(StringComparer.Ordinal);
            foreach (var visible in _analysis.VisibleModules)
                foreach (var function in visible.Declarations.OfType<FunctionDecl>())
                {
                    if (!_functions.TryGetValue(function.Name, out var list))
                        _functions[function.Name] = list = [];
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
        var imported = candidates.Where(c => _module.Imports.Any(import =>
            string.Equals(import.ModulePath, c.Module, StringComparison.Ordinal)
            && ImportBindings.Brings(import, c.Function))).ToList();
        return imported.Count == 1 ? new Symbol.Declaration(imported[0].Module, name) : null;
    }

    /// <summary>The function a receiver call <c>x.F(y)</c> applies as <c>F(x, y)</c>: the one function of that name
    /// the module sees, taking the receiver and the written arguments. Null for a reserved intrinsic member.</summary>
    private Symbol.Declaration? ReceiverFunction(CallExpr call, string member) =>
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
            foreach (var function in _module.Declarations.OfType<FunctionDecl>())
                Offer(_module.Name + "." + function.Name, _module.Name);
            foreach (var import in _module.Imports)
            {
                if (_analysis.ModuleNamed(import.ModulePath) is not { } source || ReferenceEquals(source, _module))
                    continue;
                var types = new HashSet<string>(
                    source.Declarations.Select(VariantDomains.DeclaredTypeName).OfType<string>(), StringComparer.Ordinal);
                foreach (var function in source.Declarations.OfType<FunctionDecl>())
                {
                    if (import.TypeList.Count > 0 && types.Contains(function.Name))
                        continue;
                    foreach (var qualifier in ImportBindings.QualifiersOf(import))
                    {
                        if (ImportBindings.Brings(import, function))
                            Offer(qualifier + "." + function.Name, source.Name);
                        else if (ImportBindings.Hides(import, function) && !hidden.ContainsKey(qualifier + "." + function.Name))
                            hidden[qualifier + "." + function.Name] = source.Name;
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

    internal FunctionDecl? FunctionNamed(string module, string name) =>
        Functions.TryGetValue(name, out var candidates)
            ? candidates.FirstOrDefault(c => string.Equals(c.Module, module, StringComparison.Ordinal)).Function
            : null;

    private Symbol? DeclarationNamed(string name)
    {
        if (_analysis.FunctionsByName.TryGetValue(name, out var function))
            return new Symbol.Declaration(
                _declaringModules.TryGetValue(function, out var module) ? module : _module.Name, name);
        if (_analysis.BindType(TypeRef.Simple(name)) is { } type)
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
                foreach (var declaration in visible.Declarations)
                {
                    var owner = declaration switch
                    {
                        UnionDecl union => union.Name,
                        EnumDecl e => e.Name,
                        ErrorDecl error => error.Name,
                        _ => null,
                    };
                    var foreignPrivate = !string.Equals(visible.Name, _module.Name, StringComparison.Ordinal)
                        && !VisibilityRules.IsImportable(declaration);
                    if (owner is null || _analysis.BindType(TypeRef.Simple(owner)) is not { } type
                        || foreignPrivate && type.Identity is BoundTypeIdentity.Declared { ModuleName: var boundModule }
                            && !string.Equals(boundModule, visible.Name, StringComparison.Ordinal)
                        || !seen.Add(type.Identity)
                        || _analysis.VariantDomainOf(type, InjectionScope) is not { } domain)
                        continue;
                    foreach (var name in domain.EffectiveVariants
                                 .Where(v => UnionCases.TypeOf(v) is null).Select(v => v.Name)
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
            .Select(domain => _analysis.BuiltInType(domain.Name, _module.Location))
            .ToList();

    private sealed class LambdaByReference : IEqualityComparer<LambdaExpr>
    {
        public static readonly LambdaByReference Instance = new();

        public bool Equals(LambdaExpr? x, LambdaExpr? y) => ReferenceEquals(x, y);

        public int GetHashCode(LambdaExpr obj) => RuntimeHelpers.GetHashCode(obj);
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
