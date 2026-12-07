using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis.MatchPatternPolicy;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The typing pass (#1241): it walks every expression root of a module once,
/// synthesizes a type for each value bottom-up and checks it against the slot
/// it fills top-down, and records in a <see cref="TypedModule"/> each node's
/// type, the conversion the lattice applies where the node fills a slot
/// (<see cref="ConversionLattice"/>), and what each name resolves to. The rules
/// are stated in the language reference, "Type inference".
/// </summary>
internal sealed partial class Typer
{
    private readonly ModuleDecl _module;
    private readonly ModuleAnalysis _analysis;
    private readonly TypedModule _typed;
    private readonly Dictionary<AstNode, FunctionDecl> _bodies = new(ByReference.Instance);
    private readonly Dictionary<AstNode, string> _declaringModules = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundType?> _rootSlots = new(ByReference.Instance);

    /// <summary>The values a path sets in a list that builds a record (an
    /// <c>init</c> seed, an example, a shape's or an entity's construction):
    /// see <see cref="BuildSlot"/>.</summary>
    private readonly HashSet<AstNode> _pathValues = new(ByReference.Instance);

    /// <summary>The expected values of generic union rows nothing pins
    /// (#744, C5): the row's TRULIC2145 is their cause.</summary>
    private readonly HashSet<AstNode> _unpinnedRowValues = new(ByReference.Instance);
    private readonly Dictionary<AstNode, FunctionDecl> _rowOwners = new(ByReference.Instance);
    private readonly Dictionary<AstNode, TransitionHead> _transitionHeads = new(ByReference.Instance);
    private readonly HashSet<AstNode> _opaqueRejections = new(ByReference.Instance);
    private readonly HashSet<AstNode> _ownedRejectionLeaves = new(ByReference.Instance);
    private readonly HashSet<AstNode> _functionCheckHeads = new(ByReference.Instance);
    private readonly HashSet<AstNode> _clauseFreeCheckLeaves = new(ByReference.Instance);
    /// <summary>The heads of checks no clause closes that the typing pass
    /// slots at a case (<see cref="UnclosedCase"/>): the emitter builds them,
    /// so a generic case whose instance nothing pins is refused there.</summary>
    private readonly HashSet<AstNode> _unclosedHeads = new(ByReference.Instance);

    /// <summary>The calls arrows' targets make, by their bare heads: a head
    /// that names a state of the block's union builds it there, whatever
    /// function shares the name (#744; Codex 4408041126).</summary>
    private readonly Dictionary<AstNode, CallExpr> _targetCalls = new(ByReference.Instance);

    private HashSet<string>? _moduleQualifiers;

    /// <summary>The rejection targets rows and checks name. Whether one names
    /// an error kind is the rejection rules' to judge (TRULIC2001, 2103,
    /// 2104), so a target that names nothing raises no hole of its own.</summary>
    private readonly HashSet<AstNode> _rejectionTargets = new(ByReference.Instance);

    /// <summary>The rejection targets a row expects. A row names the member
    /// and builds no value, so it owes no payload (language reference
    /// §6.1.3); every other rejection target builds the rejection the caller
    /// receives.</summary>
    private readonly HashSet<AstNode> _expectedRejections = new(ByReference.Instance);
    /// <summary>The block whose channel a transition row's expected
    /// rejection names a member of (D38): read when the row is typed, from
    /// the payloads this pass has typed by then.</summary>
    private readonly Dictionary<AstNode, TransitionsBlock> _transitionExpectedBlocks = new(ByReference.Instance);
    /// <summary>The group of facts whose channel a row of facts' expected
    /// rejection names a member of: read when the row is typed, as a
    /// command row's block is, since a check that reads a value decides it
    /// (<see cref="TransitionRejections.FactError"/>).</summary>
    private readonly Dictionary<AstNode, HandlesGroup> _factExpectedGroups = new(ByReference.Instance);

    private readonly HashSet<AstNode> _variantTests = new(ByReference.Instance);

    /// <summary>The conditions a value must be <c>Boolean</c> to fill: a
    /// <c>check</c> clause's and a transition arrow's <c>when</c> guard, each
    /// with the words a mismatch names it by (#744).</summary>
    private readonly Dictionary<AstNode, string> _conditions = new(ByReference.Instance);

    private bool? _unmarked;

    /// <summary>Whether this tree carries no handling form (§4.2): the
    /// source as written, before the rewrite marks each one.</summary>
    private bool Unmarked => _unmarked ??= _analysis.HandlingForms is null
        && !ExpressionRootEnumerator.Enumerate(_module, _analysis.BuiltOver).Any(root => Marked(root.Node));

    private static bool Marked(AstNode node) =>
        node is MatchExpr { Handling: not null } || AstWalk.Children(node).Any(Marked);
    private readonly Dictionary<AstNode, Dictionary<string, BoundType?>> _rootNames = new(ByReference.Instance);

    /// <summary>The roots of each <c>forall</c> block with a binding that
    /// states no type and names no parameter, the types each use of such a
    /// binding gives, and the type it is fixed at (#1241, D12).</summary>
    private readonly Dictionary<AstNode, (FunctionDecl Function, ForallBlock Block)> _forallRoots = new(ByReference.Instance);
    private readonly Dictionary<AstNode, List<(AstNode Site, BoundType Type)>> _bindingUses = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundType> _bindingTypes = new(ByReference.Instance);
    private bool _bindingsPinned;

    private AstNode? _root;

    /// <summary>What <see cref="Walker.Reach"/> found in <see cref="_root"/>.</summary>
    private (HashSet<AstNode> Named, HashSet<AstNode> Received, HashSet<AstNode> Nested) _reach = ([], [], []);

    /// <summary>The members the current root's predicate reads off its
    /// subject (<see cref="SubjectMemberBindings.FieldTypes"/>), or null
    /// outside an <c>is { … }</c> predicate.</summary>
    private IReadOnlyDictionary<string, TypeRef>? _subjectMembers;

    /// <summary>A fact's event binding: a value of the event
    /// union known to be the handled variant, so its members are that
    /// variant's payload fields.</summary>
    private readonly Dictionary<AstNode, (string Name, BoundType Union, string Variant)> _eventBindings = new(ByReference.Instance);
    private readonly Dictionary<AstNode, BoundType?> _returnSlots = new(ByReference.Instance);
    private VariantDomains.InjectionScope? _injectionScope;

    /// <summary>The head a transition verify row synthesizes: the entry it
    /// runs, the shape or entity it runs on, and the slot of each argument.</summary>
    private sealed record TransitionHead(
        BoundType? Owner, string Entry, Dictionary<AstNode, BoundType?> Slots, IReadOnlyList<string> Entries)
    {
        /// <summary>A generic union's block (#744, C5): the state over the
        /// union's own parameters (<c>Box&lt;T&gt;</c>), whose instantiation
        /// the row's values pin; null for every other block.</summary>
        public BoundType? Generic { get; init; }

        /// <summary>The row's expectation, read at the instantiation the
        /// arguments pin.</summary>
        public VerifyExpectation? Expected { get; init; }
    }

    private Typer(ModuleDecl module, ModuleAnalysis analysis)
    {
        _module = module;
        _analysis = analysis;
        _typed = new TypedModule(module);
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
            if (function.Body is not null)
                _bodies[function.Body] = function;
        foreach (var visible in analysis.VisibleModules)
            foreach (var declaration in visible.Declarations)
                _declaringModules[declaration] = visible.Name;
        CollectRootSlots();
        CollectOpenForallBindings();
    }

    /// <summary>The roots of every <c>forall</c> block that binds a name
    /// with no type of its own: its <c>where</c> clause and each row.</summary>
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

    /// <summary>A use of a <c>forall</c> binding that no use typed: the
    /// binding is the hole, reported once there (D12).</summary>
    private bool UntypedBindingUse(AstNode node) =>
        node is IdentifierExpr id && _typed.SymbolOf(id) is Symbol.Parameter
        && _root is not null && _forallRoots.TryGetValue(_root, out var forall)
        && forall.Block.Bindings.Any(binding => string.Equals(binding.Name, id.Name, StringComparison.Ordinal)
            && OpenBinding(forall.Function, binding) && !_bindingTypes.ContainsKey(binding));

    /// <summary>A <c>forall</c> binding that states no type and names no
    /// parameter, so its uses type it.</summary>
    internal static bool OpenBinding(FunctionDecl function, ForallBinding binding) =>
        binding.Type is null
        && !function.Params.Any(parameter => string.Equals(parameter.Name, binding.Name, StringComparison.Ordinal));

    /// <summary>
    /// Fixes each open <c>forall</c> binding at the one type its uses give
    /// across every row and the <c>where</c> clause of its block (#1241,
    /// D12), as a hole is fixed across one body. Uses that give two types
    /// are one hole at the binding that names both sites. Answers whether a
    /// binding was fixed, so the block's roots are typed again with it.
    /// </summary>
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
                    $"`{use.Type.Type.Format()}` at {use.Site.Location.Line}:{use.Site.Location.Column}"))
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

    /// <summary>The slot each root of a declaration fills: a verify row's
    /// inputs and expectation, an example's and a default's field, a check's
    /// condition.</summary>
    private void CollectRootSlots()
    {
        foreach (var declaration in _module.Declarations)
        {
            switch (declaration)
            {
                case FunctionDecl function:
                {
                    var result = _analysis.BindType(function.ReturnType);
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
                    Aggregate(shape.Name, shape.Fields, shape.Checks, shape.Examples, shape.Transitions);
                    break;
                case EntityDecl entity:
                    Aggregate(entity.Name, entity.Fields, entity.Checks, entity.Examples, entity.Transitions);
                    break;
                case UnionDecl { Transitions: { } unionTransitions } union:
                    // A union's own block (#744): the state is the union value.
                    Aggregate(union.Name, [], [], [], unionTransitions, union.TypeParams);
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
            // ScalarEqualityAnalyzer judges the comparison after any type-case
            // conversion that a function's executable row takes.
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
                // The block's own refusal (#744) is no member of any union:
                // the table holds it as an opaque rejection kind.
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
        // A whole-error slot would turn a foreign arm into a conversion error
        // before the channel can name it.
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

    /// <summary>A rejection a position names. With no declared channel it is
    /// an opaque rejection identity, a <c>ValidationError</c> of that kind
    /// (language reference, §3.5).</summary>
    private void Rejection(AstNode form, BoundType? channel)
    {
        Target(form);
        if (channel is not null) Slot(form, channel);
        else _opaqueRejections.Add(form);
    }

    /// <summary>A rejection written as a bare member: no owner, and not a
    /// constrained alias's own rejection (#751), which keeps its bare
    /// spelling.</summary>
    private RejectionForm? BareMember(AstNode form) =>
        TypeChecker.BareVariantSpelling(form) is not null
        && RejectionForms.Resolve(form) is { Owner: null } member
        && !NamesAliasRejection(form)
            ? member
            : null;

    /// <summary>
    /// The slot of a bare member written by a function's or an extern's check
    /// or by a <c>reject</c> in its body: the one channel of its clause that
    /// carries the member (language reference §4.2). The clause's channels are
    /// read where the contract rules read them
    /// (<see cref="RejectionChannels.Of"/>), so the two cannot disagree. No
    /// channel, two channels, or a call whose name is also a function's gives
    /// no slot: the head stays bare, and TRULIC3004, TRULIC2170 or TRULIC2003
    /// names it. A bare name with no argument list beside a function of that
    /// name is the member: only a call reads as one.
    /// </summary>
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

    /// <summary>The slot of a check's head that no clause closes: the union or
    /// error <see cref="RejectionHeads.JudgeUnclosed"/> resolves it to, which
    /// the emitter builds. A head it leaves unresolved, or resolves to an
    /// alias's or a record's rejection, is an opaque rejection.</summary>
    private BoundType? UnclosedCase(AstNode form) =>
        RejectionHeads.UnclosedHead(form, _analysis.BareFunctionNames) is { } unclosed
        && RejectionHeads.JudgeUnclosed(unclosed, _analysis.RejectionScope)
            is { Verdict: HeadVerdict.Resolved, Kind.Group: { IsAliasRejection: false } group }
            ? _analysis.BindTypeIn(TypeRef.Simple(group.Name), group.DeclaringModule)
            : null;

    /// <summary>The slot a <c>reject</c> fills, as for a check
    /// (<see cref="ChannelOf"/>). A bare member no single channel carries is
    /// an opaque rejection, as a check's is, so the contract rules alone
    /// report it.</summary>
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

    /// <summary>Whether <paramref name="form"/> names a constrained alias's
    /// own rejection, bare or under its alias (#751), and no declared variant
    /// of that name is visible.</summary>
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
        string name, IReadOnlyList<FieldDecl> fields, IReadOnlyList<CheckClause> checks,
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
        // A union block (#744) has no target field: its state is the owner,
        // and a generic union's is the owner over its own parameters, so an
        // arrow's target (`Make: init => Empty` of `Box<T>`) is `Box<T>`
        // rather than a variant nothing pins (#1241's TRULIC2157).
        var state = transitions.TargetField is not { } targetField
            ? owner is not null && typeParams is { Count: > 0 } && owner.TypeArguments.Count == 0
                ? owner with
                {
                    TypeArguments = [.. typeParams.Select(parameter => new BoundType(
                        TypeRef.Simple(parameter),
                        new BoundTypeIdentity.TypeParameter(_module.Name, name, parameter),
                        []))],
                }
                : owner
            : owner is null ? null : _analysis.MemberTypeOf(owner, targetField);
        foreach (var entry in transitions.Entries)
        {
            // `otherwise rejects E.Member` (#744) joins the block's channel
            // like a check's rejection.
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
                // `=> unchanged` (#744) names no target. An inherited
                // arrow's target is the union's, bound in the union's module.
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
        // The record seed (#744): each value is its field's; a path's value
        // has the field at its end as context only (BuildSlot).
        if (transitions.InitRecord is { } record && owner is not null)
            foreach (var assignment in record)
                if (assignment.Path.Count > 0)
                    BuildSlot(assignment.Value, owner, assignment.Path);
        // A fact (#744) reads the record, or the union value, and its
        // binding, which is its variant. A check is typed as a command's is:
        // a value is that value, and an owner's member names its owner.
        foreach (var group in transitions.Handles)
        {
            var events = _analysis.BindType(group.Union);
            foreach (var fact in group.Facts)
            {
                // A type case's member (#1241, D8) binds the value the case
                // holds, a value of its type.
                var held = events is null ? null : _analysis.CaseTypeOf(events, fact.Name, InjectionScope) is { } caseType
                    && caseType.Identity is not BoundTypeIdentity.Case
                        ? caseType
                        : null;
                void Root(AstNode root)
                {
                    Self(root, owner);
                    if (fact.Binding is { } binding && held is not null)
                        _rootNames[root][binding] = held;
                    else if (fact.Binding is { } wholeBinding && events is not null)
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
        // A claim block's rows (#744) call the transition as a verify row
        // does, over its bindings; its `where` is a Boolean.
        var rows = transitions.VerifyBlocks.SelectMany(block => block.Assertions)
            .Concat(transitions.ForallBlocks.SelectMany(block => block.Assertions));
        var claimRows = new HashSet<VerifyAssertion>(
            transitions.ForallBlocks.SelectMany(block => block.Assertions), ByReference.Instance);
        foreach (var assertion in rows)
        {
            if (assertion.TransitionHead() is { Target: IdentifierExpr target } head)
            {
                // A generic union's row (#744, C5) reads its state and a
                // parameter typed `T` over the union's own parameters, so
                // the values the row passes pin the instantiation.
                var generic = transitions.TargetField is null && state is { TypeArguments.Count: > 0 }
                    && state.TypeArguments.All(a => a.Identity is BoundTypeIdentity.TypeParameter)
                    ? state
                    : null;
                // A claim row is never emitted: only a verify row's slots go
                // in the table.
                var bound = TransitionRowSlots(head, name, transitions);
                var rowSlots = claimRows.Contains(assertion)
                    ? bound.Select(entry => entry.Slot).Where(slot => slot.Declared is not null).ToList()
                    : Row(assertion, bound);
                foreach (var slot in rowSlots)
                    Source(slot.Input, slot.SourceIn($"transition '{target.Name}'"));
                var slots = new Dictionary<AstNode, BoundType?>(ByReference.Instance);
                foreach (var slot in rowSlots)
                    slots[slot.Input] = generic is null ? slot.Type
                        : slot.Kind == RowSlotKind.Receiver ? generic
                        : generic.TypeArguments.FirstOrDefault(a => a.Type.Name == slot.Declared!.Name && slot.Declared.TypeArgs.Count == 0)
                          ?? slot.Type;
                _transitionHeads[head] = new TransitionHead(
                    owner, target.Name, slots, [.. transitions.Entries.Select(entry => entry.Name)])
                {
                    Generic = generic,
                    Expected = assertion.Expected,
                };
            }
            else if (TransitionFacts.SequenceOf(assertion) is { } sequence)
            {
                // A sequence of facts (#744) folds from the seed into the
                // state, or into its group's rejection.
                var group = TransitionFacts.GroupOf(transitions, sequence, _analysis, TransitionFacts.UnionsIn(_analysis));
                var events = group is null ? null : _analysis.BindType(group.Union);
                // The sequence is a list of the group's union, so a type
                // case's value stands in it as itself (#1241, D8).
                if (group is not null)
                    Slot(sequence, _analysis.BindType(new TypeRef("List", [group.Union], sequence.Location)));
                foreach (var element in sequence.Elements)
                    Slot(element, events);
                // A row that names the state it folds from (#744) names one
                // of the block's states; a whole record has none to name.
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

    /// <summary>
    /// A fact's head and an arrow's sources (#744 with #1241, D16): each is
    /// typed as a <c>match</c> arm's pattern is, over the group's union or
    /// the block's state, whether or not it binds (Codex 4407730446), so a
    /// qualifier is resolved rather than read past: one that names nothing
    /// is TRULIC2157, as in an arm. A bare name is the state's or the
    /// member's own, which the block's rules check. The names a pattern
    /// binds are in scope in each of the arrow's roots. A fact's whole-value
    /// binding (<c>Captured c</c>) keeps its own reading, the union's value
    /// (<see cref="_eventBindings"/>).
    /// </summary>
    private void ArrowPatterns(TransitionEntry? fact, TransitionArrow arrow, BoundType? state, BoundType? events)
    {
        if (arrow.Inherited)
            return;
        var roots = ExpressionRootEnumerator.ArrowNodes(arrow).ToList();
        var patterns = new List<(AstNode Pattern, BoundType? Subject, bool Seeds)>();
        // A fact's head is typed once, with its first arrow.
        if (fact?.HeadPattern is { } head and not IdentifierExpr && ReferenceEquals(arrow, fact.Arrows[0]))
            patterns.Add((head, events, head is not BindingPattern));
        else if (fact?.HeadPattern is { } bound && TransitionPatterns.Binds(bound))
            patterns.Add((bound, events, bound is not BindingPattern));
        if (arrow.SourcePatterns is { } sources)
            foreach (var source in sources)
                if (source is not IdentifierExpr)
                    patterns.Add((source, state, true));
        foreach (var (pattern, subject, seeds) in patterns)
            _transitionPatterns.Add(new TransitionPattern(pattern, subject, seeds ? roots : []));
        if (arrow.SourcePatterns is { Count: > 1 } list)
            _sourceLists.Add(list);
    }

    /// <summary>
    /// A source pattern that binds a name the arrow already binds (#744 with
    /// #1241, D16): the transition's parameter, the fact head's binder, or
    /// the fact's whole-value binding. The arrow's roots read each name as
    /// one value, so TRULIC2003 at the source's binder, naming both. Raised
    /// once the patterns are typed (<see cref="TypeTransitionPatterns"/>).
    /// </summary>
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
            var spelled = TrulicExpressionFormatter.Format(head);
            if (fact.Binding is { } whole)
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

    /// <summary>
    /// The names the generated code already gives an arrow (#744 with
    /// #1241, D16; local recheck R1): every entry and <c>Apply</c> take the
    /// host as <c>self</c>, <c>Apply</c> takes the fact as <c>event</c>, and
    /// an entry takes each capability of the block by its camel-cased name.
    /// A match arm's binder is renamed away from the same names
    /// (<see cref="MatchBindingShadowRenamer"/>); a head's or a source's
    /// binder is the name the arrow reads, so it is refused instead.
    /// </summary>
    private static List<(string Name, string What)> Reserved(bool fact, IReadOnlyList<string> capabilities)
    {
        var reserved = new List<(string Name, string What)> { ("self", "the host a transition takes") };
        if (fact)
            reserved.Add(("event", "the fact `Apply` takes"));
        foreach (var capability in capabilities)
        {
            var what = $"the capability `{capability}` the transition takes";
            reserved.Add((capability, what));
            reserved.Add((CodeGen.CommonEmitter.ToCamelCase(capability), what));
        }
        return reserved;
    }

    /// <summary>A fact's head binders against the names <c>Apply</c>
    /// takes, once per member.</summary>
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

    /// <summary>
    /// Types the patterns <see cref="ArrowPatterns"/> collected, before any
    /// root: each binder takes the type its position holds, and each root of
    /// its arrow reads it by that type. The first pattern of a source list
    /// that binds a name answers for the list; patterns that bind other
    /// names, or a name at another type, are TRULIC2174.
    /// </summary>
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
            _typed.RecordHole(node, new TypedModule.Hole(cascade, [node]));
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

    /// <summary>
    /// A source list's patterns bind the same names with the same types
    /// (#744, #1241 D16): the guard, the target and the checks read them
    /// whichever source the arrow left. TRULIC2174 at the first pattern that
    /// differs from the first, naming both.
    /// </summary>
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
                        + $"`{theirs.Type.Format()}` in `{Spelled(first)}` and `{mine.Type.Format()}` in `{Spelled(other)}`; "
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

    /// <summary>A root that reads <c>self</c>, the shape or entity it
    /// belongs to.</summary>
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

    /// <summary>The field a path of names reaches from
    /// <paramref name="owner"/>, each read where its record is declared:
    /// <c>H.P</c> is the <c>P</c> of the record <c>H</c> holds.</summary>
    private BoundType? PathSlot(BoundType? owner, IReadOnlyList<string> path)
    {
        var slot = owner;
        foreach (var segment in path)
            slot = slot is null ? null : _analysis.MemberTypeOf(slot, segment);
        return slot;
    }

    /// <summary>The slot of the field <paramref name="path"/> names in
    /// <paramref name="owner"/>, and what declares it.</summary>
    private void FieldSlot(AstNode value, BoundType owner, IReadOnlyList<string> path)
    {
        Slot(value, PathSlot(owner, path));
        Source(value, FieldSource(owner, path));
    }

    /// <summary>
    /// The slot of a field a list that builds a record sets. A whole field is
    /// <see cref="FieldSlot"/>'s. A path is refused (TRULIC2010, its one
    /// error), so its value takes the field at the path's end as its context
    /// only: bare braces there are typed, and no slot rule judges the value.
    /// </summary>
    private void BuildSlot(AstNode value, BoundType owner, IReadOnlyList<string> path)
    {
        if (path.Count > 1) _pathValues.Add(value);
        FieldSlot(value, owner, path);
    }

    private static string FieldSource(BoundType owner, IReadOnlyList<string> path) =>
        $"field '{string.Join(".", path)}' of '{owner.Type.Name}'";

    private void TargetCall(AstNode target)
    {
        if (target is CallExpr { Target: IdentifierExpr head } call)
            _targetCalls[head] = call;
    }

    /// <summary>A row's input or expected value: the row rules own whether
    /// it fits (TRULIC2115, TRULIC2116), so the slot backstop does not
    /// report it a second time; nor an operand of an operator.</summary>
    private void RowSlot(AstNode node, BoundType? slot)
    {
        Slot(node, slot);
        _rowSlots.Add(node);
    }

    private readonly HashSet<AstNode> _rowSlots = new(ByReference.Instance);

    /// <summary>The row inputs whose slot's written type names nothing.</summary>
    private readonly HashSet<AstNode> _undefinedSlots = new(ByReference.Instance);
    private readonly HashSet<AstNode> _rowComparisons = new(ByReference.Instance);
    private readonly HashSet<AstNode> _equalityComparisons = new(ByReference.Instance);

    /// <summary>What declares the slot a value fills, for a refusal to name
    /// (<c>parameter 'b' of function 'Echo'</c>): recorded where the slot is
    /// read, and absent where the position names itself, as a return does.
    /// The first description recorded for a value stands.</summary>
    private readonly Dictionary<AstNode, string> _slotSources = new(ByReference.Instance);

    private void Source(AstNode node, string? source)
    {
        if (source is not null && !_slotSources.ContainsKey(node)) _slotSources[node] = source;
    }

    /// <summary>What declares <paramref name="node"/>'s slot: its own
    /// description, or that of the value whose result or item it is (a
    /// branch of an <c>if</c>, the payload of a <c>Some</c>, an element of a
    /// list builder), which fills its slot through it.</summary>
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

    /// <summary>How a refusal names a callee: its spelling.</summary>
    private static string CalleeSpelled(AstNode target, string noun) => target switch
    {
        IdentifierExpr id => $"{noun} '{id.Name}'",
        QualifiedIdentifierExpr path => $"{noun} '{string.Join(".", path.Parts)}'",
        _ => "the callee",
    };

    /// <summary>The reads a guard proves hold a value (#1360,
    /// <see cref="OptionPresence"/>).</summary>
    private ISet<AstNode> _present = new HashSet<AstNode>(ByReference.Instance);

    /// <summary>Guarded reads that stay an <c>Option</c>: a match subject and
    /// an operand compared with an <c>Option</c>.</summary>
    private readonly HashSet<AstNode> _keepsOption = new(ByReference.Instance);

    /// <summary>Reads no slot types that want a payload: an operand, and the
    /// receiver of a member the <c>Option</c> does not declare
    /// (<c>Value</c> and <c>Text</c> are its own).</summary>
    private readonly HashSet<AstNode> _wantsPayload = new(ByReference.Instance);

    /// <summary>The <c>Option</c> type of each read narrowed to its payload,
    /// for the next round of a root (#1360).</summary>
    private readonly Dictionary<AstNode, BoundType> _narrowedFrom = new(ByReference.Instance);

    /// <summary>The sibling merges a round refused with no slot at all, and
    /// the generic constructions whose own evidence a round refused (no slot
    /// gave their instance). A pin can reach either again through any route
    /// that re-types the value (a receiver of <c>add</c>/<c>set</c>, a fold's
    /// accumulator, <c>List.Repeat</c>, a wrapper or a branch), and a reader's
    /// type is no target there either (§3.3.1), so each stays refused while a
    /// pinned value is typed, whatever the route.</summary>
    private readonly HashSet<AstNode> _contextFreeMerges = new(ByReference.Instance);

    /// <summary>The type each part a reader's pin reaches had in the round
    /// with no pins, kept across the rounds of one root pass
    /// (<c>Walker.KeepUnpinnedTypes</c>).</summary>
    private readonly Dictionary<AstNode, BoundType?> _unpinnedTypes = new(ByReference.Instance);

    private LetStatement? _unannotated;

    /// <summary>A test's view of the incremental sites of retyped <c>let</c>s:
    /// the sites one collection of each root holds, the sites collected again,
    /// and each scope type that differs from a full collection with the final
    /// <c>let</c> types (<see cref="SiteIndex"/>).</summary>
    internal sealed class SiteAudit
    {
        public int Sites { get; set; }
        public int Collected { get; set; }
        public long Visits { get; set; }
        /// <summary>The joins of a branch's own results that an unread merge computed.</summary>
        public long Joins { get; set; }
        public List<string> Differences { get; } = [];
    }

    [ThreadStatic] internal static SiteAudit? Audit;

    /// <summary>The <c>let</c>s over a refused construction that a slot reads
    /// in this root: they keep a type (§3.3.1).</summary>
    private readonly HashSet<LetStatement> _readRefused = new(ByReference.Instance);

    private BoundType Boolean(AstNode at) => _analysis.BuiltInType("Boolean", at.Location);

    /// <summary>A condition fills a <c>Boolean</c> slot, and a value of
    /// another type there is TRULIC2004 rather than a host compile failure.</summary>
    private void Condition(AstNode node, string clause)
    {
        Slot(node, Boolean(node));
        _conditions[node] = clause;
    }

    /// <summary>The typed table of <paramref name="module"/>, read as if
    /// <paramref name="unannotated"/> wrote no type: the editor greys an
    /// annotation whose table types the <c>let</c> the same (#1241, D10).</summary>
    public static TypedModule Type(ModuleDecl module, ModuleAnalysis analysis, LetStatement? unannotated = null)
    {
        var typer = new Typer(module, analysis)
        {
            _unannotated = unannotated,
            _present = OptionPresence.PresentReads(module, analysis.BuiltOver),
        };
        typer.TypeTransitionPatterns();
        var roots = ExpressionRootEnumerator.Enumerate(module, analysis.BuiltOver).ToList();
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
        var sites = new SiteIndex(root, _analysis);
        var env = ImmutableDictionary.Create<string, Symbol>(StringComparer.Ordinal);
        var subjectFields = SubjectMemberBindings.FieldTypes(root.PredicateSubject, _analysis);
        foreach (var name in root.Scope.Keys)
        {
            // A transition's root reads the fields of its record bare (#744),
            // where no parameter, binding or binder of the arrow takes the name.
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
        // A `let` whose value only a later use can type (`let tags = [];`
        // then `tags.add(name)`) is typed again with that use's type as its
        // slot, so the whole body is one unit (#1241, D1). The rounds run
        // until no use pins a new `let`, so a chain of such lets of any
        // length is reached; each round that goes on pins one more, so a
        // cycle has at most as many rounds as the root has lets; a restart
        // (below) begins a new cycle.
        var pins = new Dictionary<LetStatement, BoundType>(ByReference.Instance);
        // A `let` is typed as if the type its uses give were written on it
        // where they give it sibling types (§3.15.3), or, once settled, where
        // it gives a construction that is refused only once the `let` is pinned its
        // conflicting evidence, or the instance of a construction that only
        // a later round infers. Once a cycle of rounds ends, the rounds start
        // again from the state with no other pin (§3.3.1, #1473). Each restart
        // adds a `let`, so there are at most as many restarts as lets.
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
            using (ExpressionTypes.KnownTypes(_typed.RecordedTypeOf))
            using (BoundSites.TypedLets(sites.Lets))
                walker.Root(root.Node, env);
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
            // A merge that no read gives its type is judged as unread only
            // once the reads of the root are known (§3.3.1).
            pinned |= !_readsKnown && walker.DeferredUnread;
            _readsKnown = true;
            // A slot reads a `let` over a refused construction: it keeps its type
            // from the first round on. Each restart adds a `let`.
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
        if (Audit is { } audit) sites.Verify(audit);
        foreach (var scoped in sites.Lets)
            _typed.RecordLetScope(scoped.Key.Item1, scoped.Key.Item2, scoped.Value);
        var parents = ParentsWithin(root.Node);
        // A value of another declaration is no cascade: both its type and its
        // slot's are known, so only an error inside the value, or inside the
        // list, option or branch that holds it, causes it.
        List<AstNode> Causes(AstNode node) =>
            walker.IsItsOwnCause(node) ? [node]
            : walker.RefusesAsAnotherDeclaration(node) ? [OutermostHolder(node, parents)]
            : CausesOf(node, root.Node, parents);
        foreach (var (node, message, code, branchJoin) in walker.Causes())
            _typed.ReportHole(new Diagnostic(code, message, DiagnosticSeverity.Error, node.Location), root.Node,
                Causes(node), walker.IsSlotRefusal(node), branchJoin ? node : null);
        foreach (var (node, cascade) in walker.Holes())
            _typed.RecordHole(node, new TypedModule.Hole(cascade, Causes(node)));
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
    }

    /// <summary>Whether the typing pass knows which merges of the root a
    /// read gives their type (<see cref="TypedModule.IsReadMerge"/>).</summary>
    private bool _readsKnown;

    private void ForgetRoundsWithin(AstNode node)
    {
        _typed.ForgetRound(node);
        foreach (var child in AstWalk.Children(node)) ForgetRoundsWithin(child);
    }

    /// <summary>Each node of a root, by reference, mapped to the node that
    /// holds it.</summary>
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

    /// <summary>The outermost list, option or branch whose results or items
    /// hold <paramref name="node"/> (<see cref="Holds"/>), or the node
    /// itself: a refusal at such a holder is the value's own cause.</summary>
    private static AstNode OutermostHolder(AstNode node, Dictionary<AstNode, AstNode> parents)
    {
        var outermost = node;
        for (var at = node; parents.TryGetValue(at, out var parent); at = parent)
            if (Holds(parent, node, 0))
                outermost = parent;
        return outermost;
    }

    /// <summary>
    /// What a hole at <paramref name="node"/> reads, where another rule's
    /// error is its cause (Codex P3): the innermost statement that holds it
    /// (the root itself for an expression root), and the binding of each
    /// local its names read. An error elsewhere in the body is independent of
    /// it.
    /// </summary>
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

    /// <summary>The number of <c>let</c> statements in a root.</summary>
    private static int LetsWithin(AstNode node) =>
        (node is LetStatement ? 1 : 0) + AstWalk.Children(node).Sum(LetsWithin);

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
        // A binding with no type of its own takes the one its uses give
        // (D12); nothing pinning it is TRULIC3009.
        var bound = declared is null
            ? _bindingTypes.TryGetValue(binding, out var inferred) ? inferred : null
            : _analysis.BindType(declared);
        _typed.RecordType(binding, bound);
        if (bound is null && declared is not null)
            _typed.ReportHole(TypeNotInferred(binding, $"the type of `{binding.Name}` cannot be inferred here"), binding, [binding]);
        if (binding.Type is not null)
            _typed.RecordType(binding.Type, _analysis.BindType(binding.Type));
    }

    /// <summary>The bound sites of one root, by node and by place: a tree the
    /// <c>self</c> normalization rebuilt reaches its site by place. A
    /// <c>let</c> the walk types is read at the type <see cref="Retype"/> gives
    /// it; the sites as the syntax alone reads them stay at hand.</summary>
    private sealed class SiteIndex
    {
        private readonly ExpressionRoot? _root;
        private readonly ModuleAnalysis _analysis;
        private readonly Dictionary<(SourceLocation, string), TypeRef?> _lets = new();
        private readonly Places _syntactic;
        private readonly Places _live;
        private readonly Dictionary<AstNode, AstNode> _parents = new(ByReference.Instance);

        /// <summary>The places whose sites a retyped <c>let</c> changes and
        /// that are not collected again yet, all and by the statement of the
        /// <c>let</c>'s block that holds them.</summary>
        private readonly HashSet<(Type, SourceLocation, SourceLocation?)> _stale = [];
        private readonly Dictionary<AstNode, HashSet<(Type, SourceLocation, SourceLocation?)>> _pending = new(ByReference.Instance);
        private HashSet<(Type, SourceLocation, SourceLocation?)> _marking = [];

        /// <summary>Whether a retype collects every site again: the walk reads
        /// a tree the <c>self</c> normalization rebuilds, or a <c>let</c>
        /// outside a block.</summary>
        private bool _all;

        public SiteIndex(ExpressionRoot? root, ModuleAnalysis analysis)
        {
            _root = root;
            _analysis = analysis;
            var sites = root is null ? [] : BoundSites.Collect(root.Value, analysis, static _ => true);
            if (Audit is { } audit) audit.Sites += sites.Count;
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

        /// <summary>The scope type of each <c>let</c> the walk retyped.</summary>
        public Dictionary<(SourceLocation, string), TypeRef?> Lets => _lets;

        public BoundSite? Find(AstNode node)
        {
            if (_stale.Count > 0 && (_all || _stale.Contains(Place(node)))) Refresh(node);
            return _live.Find(node);
        }

        public BoundSite? FindSyntactic(AstNode node) => _syntactic.Find(node);

        /// <summary>Reads <paramref name="let"/> at <paramref name="type"/>, or
        /// with no type, in the sites of its scope that read its name, or a name
        /// whose value reads it; the rest keep what they read. Those sites are
        /// collected again, from the statement of the <c>let</c>'s block that
        /// holds them, when one of them is first looked up.</summary>
        public void Retype(LetStatement let, TypeRef? type)
        {
            _lets[(let.Location, let.Name)] = type;
            if (_root is null) return;
            if (_all || !_parents.TryGetValue(let, out var parent) || parent is not Block block)
            {
                _all = true;
                _stale.Add(Place(_root.Value.Node));
                return;
            }
            // Only a later statement that mentions a name can read it, so the
            // block's mentions, indexed once, give the statements to mark.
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

        /// <summary>The statements of <paramref name="block"/>, by position
        /// (the trailing value last), that mention each name, and the position
        /// of each statement.</summary>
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

        /// <summary>Marks each node under <paramref name="node"/> that reads one
        /// of <paramref name="names"/>, the whole of a lambda, <c>match</c> or
        /// <c>table</c> that does (its binders take their types from it), and
        /// adds the name of a <c>let</c> whose value reads one.</summary>
        private bool Stale(AstNode node, HashSet<string> names)
        {
            if (Audit is { } visits) visits.Visits++;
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

        /// <summary>Collects again the statement that holds
        /// <paramref name="looked"/>, with the statements it holds; the other
        /// statements wait for a lookup of their own.</summary>
        private void Refresh(AstNode looked)
        {
            using (ExpressionTypes.KnownTypes(static _ => null))
            using (BoundSites.TypedLets(_lets))
            {
                if (_all)
                {
                    _stale.Clear();
                    Take(BoundSites.Collect(_root!.Value, _analysis, static _ => true));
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
                    var types = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
                    foreach (var pair in seed.Types) types[pair.Key] = pair.Value;
                    var retyped = new Dictionary<string, TypeRef?>(StringComparer.Ordinal);
                    foreach (var before in ((Block)_parents[statement]).Statements.TakeWhile(s => !ReferenceEquals(s, statement)))
                        if (before is LetStatement let && reads.Contains(let.Name))
                        {
                            if (_lets.TryGetValue((let.Location, let.Name), out var type)) retyped[let.Name] = type;
                            else retyped.Remove(let.Name);
                        }
                    foreach (var pair in retyped)
                    {
                        if (pair.Value is { } type && ExpressionTypes.ScopeName(type, _analysis) is { } named) scope[pair.Key] = named;
                        else scope.Remove(pair.Key);
                        if (pair.Value is { } typed) types[pair.Key] = typed;
                        else types.Remove(pair.Key);
                    }
                    Take(BoundSites.CollectFrom(seed, node, scope, types, _analysis, at => stale.Contains(Place(at))));
                }
            }
        }

        /// <summary>The type the value of <paramref name="let"/> gives at its own
        /// site, where the names it reads hold their current types.</summary>
        public TypeRef? Reinferred(LetStatement let)
        {
            if (Find(let.Value) is not { } own) return null;
            using (ExpressionTypes.KnownTypes(static _ => null))
            using (BoundSites.TypedLets(_lets))
                return ExpressionTypes.InferLetTypeRef(let, own.Scope, own.Types, _analysis);
        }

        private void Take(IReadOnlyList<BoundSite> sites)
        {
            if (Audit is { } audit) audit.Collected += sites.Count;
            _live.Replace(sites);
        }

        /// <summary>Reports each scope type, bound type and scope name a site gives
        /// a name its node reads, or a callback's parameter or an arm's binders at
        /// its body, that a full collection with the final <c>let</c> types does
        /// not give.</summary>
        public void Verify(SiteAudit audit)
        {
            if (_root is not { } root || _all) return;
            while (_pending.Count > 0) Refresh(_pending.Keys.First());
            IReadOnlyList<BoundSite> full;
            using (ExpressionTypes.KnownTypes(static _ => null))
            using (BoundSites.TypedLets(_lets))
                full = BoundSites.Collect(root, _analysis, static _ => true);
            var seen = new HashSet<(Type, SourceLocation, SourceLocation?)>();
            foreach (var expected in full)
            {
                if (!seen.Add(Place(expected.Node)) || _live.Find(expected.Node) is not { } live) continue;
                var names = new HashSet<string>(StringComparer.Ordinal);
                FreeIdentifiers.CollectHeads(expected.Node, names);
                if (_parents.TryGetValue(expected.Node, out var parent))
                {
                    if (parent is LambdaExpr lambda && ReferenceEquals(lambda.Body, expected.Node)) names.Add(lambda.Parameter);
                    if (parent is MatchArm arm && _parents.TryGetValue(arm, out var owner) && owner is MatchExpr match)
                        names.UnionWith(ExpressionTypes.ArmBoundNames(match, arm));
                }
                foreach (var name in names)
                {
                    var want = expected.Types.TryGetValue(name, out var w0) ? w0 : null;
                    var have = live.Types.TryGetValue(name, out var h0) ? h0 : null;
                    if (!SameScopeType(want, have))
                        audit.Differences.Add($"`{name}` at {expected.Node.Location}: {have?.Format() ?? "none"}, a full collection {want?.Format() ?? "none"}");
                    var wantBound = expected.BoundTypes.TryGetValue(name, out var wb) ? wb : null;
                    var haveBound = live.BoundTypes.TryGetValue(name, out var hb) ? hb : null;
                    if (!(wantBound is null ? haveBound is null : haveBound is not null && ModuleAnalysis.SameType(wantBound, haveBound)))
                        audit.Differences.Add($"`{name}` at {expected.Node.Location}: bound {haveBound?.Type.Format() ?? "none"}, a full collection {wantBound?.Type.Format() ?? "none"}");
                    var wantName = expected.Scope.TryGetValue(name, out var wn) ? wn : null;
                    var haveName = live.Scope.TryGetValue(name, out var hn) ? hn : null;
                    if (!string.Equals(wantName, haveName, StringComparison.Ordinal))
                        audit.Differences.Add($"`{name}` at {expected.Node.Location}: scope name {haveName ?? "none"}, a full collection {wantName ?? "none"}");
                }
            }
        }

        public bool SameScopeType(TypeRef? left, TypeRef? right) =>
            ReferenceEquals(left, right)
            || left is not null && right is not null
            && _analysis.BindType(left) is { } leftType && _analysis.BindType(right) is { } rightType
            && ModuleAnalysis.SameType(leftType, rightType);

        /// <summary>Whether <paramref name="holder"/> holds <paramref name="node"/>.</summary>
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

            /// <summary>Takes the first site <paramref name="sites"/> gives
            /// each node and each place, in place of the one held.</summary>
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
        Typer typer, SiteIndex sites, BoundType? returnSlot, FunctionDecl? rowOwner,
        Dictionary<string, BoundType?>? rootNames,
        (string Name, BoundType Union, string Variant)? eventBinding,
        IReadOnlyDictionary<LetStatement, BoundType> pins)
    {
        /// <summary>The slot each value was checked against.</summary>
        private readonly Dictionary<AstNode, BoundType> _expectedAt = new(ByReference.Instance);

        private readonly HashSet<AstNode> _functionArguments = new(ByReference.Instance);

        /// <summary>Lets that state no type and whose value has none of its own.</summary>
        private readonly List<LetStatement> _unfinishedLets = [];

        /// <summary>Merges of refused constructions (a list literal, <c>if</c>,
        /// <c>match</c> or <c>table</c>) whose read gives them their type
        /// without a pin (see <see cref="PinUnfinishedLets"/>).</summary>
        private readonly List<LetStatement> _readMerges = [];

        /// <summary>
        /// The values whose slot is inherited from a reader's pin (§3.3.1):
        /// an unannotated <c>let</c>'s value typed at the type a later read
        /// gives it (#1241), and every part that type reaches unchanged (a
        /// branch result, a list element, an open map entry, a <c>Some</c>
        /// payload, a generic construction's or variant's field, a <c>map</c>
        /// callback's result, a fold's seed and step). A slot written at the
        /// merge ends it. Such a slot is no contextual target: a sibling merge
        /// and repeated generic evidence there are judged as with none.
        /// </summary>
        private readonly HashSet<AstNode> _inherited = new(ByReference.Instance);

        /// <summary>The fields of generic constructions whose instance their
        /// own fields infer: a slot one of them takes is given by its peers.</summary>
        private readonly HashSet<AstNode> _givenByPeers = new(ByReference.Instance);

        /// <summary>The generic constructions this round refused for a sibling
        /// pair, each with its field values at a parameter with a sibling pair.</summary>
        public Dictionary<AstNode, List<AstNode>> RefusedConstructions { get; } = new(ByReference.Instance);

        /// <summary>The generic constructions this round could not infer an
        /// instance for, each with its field values at a type parameter.</summary>
        public Dictionary<AstNode, List<AstNode>> UninferredConstructions { get; } = new(ByReference.Instance);

        /// <summary>The depth of the values being typed at a reader's pin.</summary>
        private int _pinnedValues;

        /// <summary>
        /// Under a reader's pin, the slot a peer gives each value: the slot
        /// that the own type of a field of the same generic construction, or
        /// of another result of a list, a branch or an open map literal, gives
        /// it, or the slot derived from its holder's. Null where only the
        /// reader gives a slot, or where the other results' own types differ
        /// (§3.3.1, #1473).
        /// </summary>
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
                // An open builder (`[]`, `Map {}`) takes its element from the pin,
                // so an `add`/`set` item on it does too; so does a repeated item.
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

        /// <summary>The field values whose declared type mentions a type
        /// parameter: only those take their slot from the instance. A field
        /// declared at a fixed type (<c>Tag: Id</c>) is a slot written at the
        /// merge (§3.3.1).</summary>
        private IEnumerable<AstNode> ParameterisedFields(IEnumerable<FieldAssignment> assignments, IReadOnlyList<FieldDecl>? fields) =>
            assignments.Where(assignment => assignment.Path.Count == 1
                && fields?.FirstOrDefault(field => field.Name == assignment.Path[0]) is { } field
                && _analysis.BindType(field.Type) is { } declared && MentionsTypeParameter(declared))
                .Select(assignment => assignment.Value);

        private IReadOnlyList<FieldDecl>? GenericPayloadOf(Symbol.Variant variant) =>
            _analysis.VariantDomainOf(_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner, typer.InjectionScope)
                ?.PayloadOf(variant.Name);

        /// <summary>Whether a receiver's type is declared (§3.3.1): a
        /// parameter, an annotated <c>let</c>, a function's return, a field
        /// declared at a fixed type or read off a declared value, or what an
        /// element-keeping operation (<c>filter</c>, <c>drop</c>, <c>add</c>,
        /// …) or an unannotated <c>let</c> takes from one. A callback's or a
        /// fold's parameter is declared when its source is. Any other receiver
        /// (a literal, a join, a <c>map</c> result, <c>List.Repeat</c>, an
        /// accumulator its seed infers) is typed by its own items, and is no
        /// target for an added item.</summary>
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

        /// <summary>A call of a user function, spelled <c>F(x)</c> or
        /// <c>x.F()</c>: its return is declared. The UFCS rewrite spells the
        /// second as the first, so both readings must agree.</summary>
        private bool CallsAFunction(CallExpr call) =>
            CalledFunction(call) is not null
            || call.Target is MemberAccessExpr or QualifiedIdentifierExpr { Parts.Count: > 1 }
               && CalledMember(call.Target) is { } name
               && IntrinsicCallSignatures.CollectionOperation(name) is null
               && _typed.SymbolOf(call.Target) is not Symbol.Variant and not Symbol.BuiltIn
               && typer.FunctionSymbol(name) is not null;

        /// <summary>An intrinsic call on a value whose result its receiver's
        /// element types: one that keeps the element (<c>filter</c>,
        /// <c>add</c>), takes one (<c>reduce</c>, <c>max</c>, <c>get</c>), or
        /// reads the keys or values; not <c>map</c>, <c>fold</c> or a
        /// string split, whose result a callback, a seed or the call types.</summary>
        private bool TakesFromReceiver(CallExpr call) =>
            CalledFunction(call) is null && IntrinsicMember(call.Target) is { Name: var name, Receiver: not null }
            && _typed.SymbolOf(call.Target) is not Symbol.BuiltIn
            && IntrinsicCallSignatures.CollectionOperation(name)?.ResultKind is null
                or CollectionResultKind.Receiver or CollectionResultKind.Walk or CollectionResultKind.ReduceElement
                or CollectionResultKind.ElementOption or CollectionResultKind.MapKeys or CollectionResultKind.MapValues;

        /// <summary>The subject each arm binder reads: a binder is declared
        /// when its subject is (§3.3.1).</summary>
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

        /// <summary>A path's last field is declared where its declared type
        /// names no type parameter, or where the value it is read off is.</summary>
        private bool DeclaredPath(IReadOnlyList<string> parts, AstNode node, ImmutableDictionary<string, Symbol> env)
        {
            if (parts.Count == 1) return DeclaredName(env.GetValueOrDefault(parts[0]), node, env);
            if (!ValueHead(parts, env, _current) || !env.TryGetValue(parts[0], out var head)) return true;
            var owner = parts.Count == 2
                ? SymbolType(head, node)
                : typer.ResolvePath([.. parts.Take(parts.Count - 1)], env, _current) is { } prefix ? SymbolType(prefix, node) : null;
            return !ParameterisedMember(owner, parts[^1]) || DeclaredPath([.. parts.Take(parts.Count - 1)], node, env);
        }

        /// <summary>Whether a field's declared type names a type parameter of
        /// its owner; unknown when the owner is not a declared shape.</summary>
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

        /// <summary>A collection operation whose result keeps the receiver's
        /// element: <c>add</c>, <c>set</c>, <c>filter</c>, <c>drop</c>, …</summary>
        private bool KeepsElement(CallExpr call) =>
            CalledFunction(call) is null && IntrinsicMember(call.Target) is { Name: var name, Receiver: not null }
            && IntrinsicCallSignatures.CollectionOperation(name) is
                { ResultKind: CollectionResultKind.Receiver or CollectionResultKind.Walk };

        /// <summary>The receiver of a member call: the object of
        /// <c>(…).add</c>, or the path before the member of <c>r.add</c>.</summary>
        private static AstNode? ReceiverOf(AstNode target) => target switch
        {
            MemberAccessExpr member => member.Object,
            QualifiedIdentifierExpr { Parts.Count: 2 } path => new IdentifierExpr(path.Parts[0], path.Location),
            QualifiedIdentifierExpr { Parts.Count: > 2 } path =>
                new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
            _ => null,
        };

        /// <summary>The callbacks whose parameter takes its type from a source
        /// typed by its own items (§3.3.1).</summary>
        private readonly HashSet<LambdaExpr> _inferredParameters = new(ByReference.Instance);

        private void Parameterised(LambdaExpr callback, bool declared)
        {
            if (declared) _inferredParameters.Remove(callback);
            else _inferredParameters.Add(callback);
        }

        /// <summary>A builder whose element no value states: <c>[]</c>,
        /// <c>Map {}</c>, or an <c>add</c>/<c>set</c> on one.</summary>
        private static bool OpenBuilder(AstNode receiver) => receiver switch
        {
            ListExpr { Elements.Count: 0 } => true,
            ConstructExpr map when OpenMap(map) && map.Assignments.Count == 0 => true,
            CallExpr { Target: MemberAccessExpr { Object: var inner } } call
                when CalledMember(call.Target) is "add" or "set" => OpenBuilder(inner),
            _ => false,
        };

        /// <summary>
        /// Pins each unfinished <c>let</c> at the one type its uses give: a
        /// slot a use fills, an item a use adds (<c>tags.add(name)</c>), or
        /// the other operand of an equality. Uses that give two types are one
        /// hole at the value that names both sites, except where they are
        /// siblings (<see cref="WrittenType"/>): that type is pinned as written.
        /// The uses of every <c>let</c> of a chain (<c>let a = []; let e = a;</c>)
        /// are the uses of its first value. A <c>let</c> pinned at a slot's type,
        /// or with no use left that a later round may type, is
        /// <paramref name="settled"/>. Answers whether a new pin was found, so
        /// the root is typed again.
        /// </summary>
        public bool PinUnfinishedLets(AstNode root, Dictionary<LetStatement, BoundType> pins, HashSet<LetStatement> written,
            HashSet<LetStatement> settled)
        {
            if (_unfinishedLets.Count == 0 && _readMerges.Count == 0) return false;
            var uses = new Dictionary<LetStatement, List<(AstNode Site, BoundType Type)>>(ByReference.Instance);
            var peers = new HashSet<AstNode>(ByReference.Instance);
            var open = new HashSet<LetStatement>(ByReference.Instance);
            var unfinished = new HashSet<LetStatement>(_unfinishedLets, ByReference.Instance);
            // A chain whose uses give two types is judged at its first value,
            // with the uses of all its lets in source order.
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
            // The other unfinished `let`s whose pins give a use with no type yet
            // its type: in another field at a type parameter of the field the
            // use stands in, of any construction that holds it (also through a
            // construction in that field), beside `==` or `!=`, or as the item
            // of an `add`/`set` on it. Each pair is one wait-connected group.
            var frames = new List<(ConstructExpr Holder, AstNode Field)>();
            var waits = new List<(LetStatement Let, LetStatement Other)>();
            // The `let`s whose value holds a use that waits.
            var enclosing = new List<LetStatement>();
            var holding = new HashSet<LetStatement>(ByReference.Instance);
            IEnumerable<LetStatement> Inside(AstNode value) => value is ConstructExpr inner
                ? inner.Assignments.Where(assignment => _givenByPeers.Contains(assignment.Value)).SelectMany(assignment => Inside(assignment.Value))
                : EvidenceLets(value);
            // Each field value's type parameters and unfinished evidence, read once:
            // every use in a wide construction asks for each of its fields.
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
                        // A peer gives the type beside the use: a construction's
                        // other fields, an added item, or the other operand.
                        if (!(_expectedAt.TryGetValue(node, out var slot) && !Unfinished(slot))
                            || givenByPeers && _inherited.Contains(node))
                            peers.Add(node);
                    }
                    else
                    {
                        // A use outside a construction's field whose type a later
                        // round may give (`let b = if (c) { a } else { a }`).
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
                    // A peer types the `let` only once no use before it in
                    // source order waits for a type (§3.15.3). Nor does a use,
                    // while a use inside the `let`'s own value waits.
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
                // The value of each `let` the chain reads back to is used at
                // the two types too: the one hole is at the chain's first
                // value, which is where a type is missing, and no rule reports
                // the others.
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
                        $"`{use.Type.Type.Format()}` at {use.Site.Location.Line}:{use.Site.Location.Column}"))
                    + $", which are not one type. State it: `let {origin.Name}: … = …`");
            }
            // With nothing else to pin, an earlier use waits in vain: in each
            // group the waits connect, the `let` whose typing peer comes first
            // in source order is pinned, and the next round reads the others
            // with that pin. A `let` whose value holds a waiting use comes
            // after the `let`s it holds.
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

        /// <summary>The type that uses at sibling types give a <c>let</c>, as
        /// if written on it: the first slot's, else the first peer's
        /// (<paramref name="peers"/>); null where a use's type is neither that
        /// type nor its sibling (§3.15.3, #1473).</summary>
        private BoundType? WrittenType(List<(AstNode Site, BoundType Type)> uses, HashSet<AstNode> peers)
        {
            var typing = Typing(uses, peers);
            foreach (var use in uses)
                if (!ModuleAnalysis.SameType(use.Type, typing.Type) && SiblingJoin([typing, use], _analysis) is null)
                    return null;
            return typing.Type;
        }

        /// <summary>The type parameters the field of <paramref name="construct"/>
        /// whose value is <paramref name="value"/> is declared at.</summary>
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

        /// <summary>The use that types a <c>let</c>: its first slot, else its first peer.</summary>
        private static (AstNode Site, BoundType Type) Typing(List<(AstNode Site, BoundType Type)> uses, HashSet<AstNode> peers)
        {
            var typing = uses.FirstOrDefault(use => !peers.Contains(use.Site));
            return typing.Site is null ? uses[0] : typing;
        }

        /// <summary>The <c>let</c>s whose type <paramref name="value"/>, a field
        /// value, gives the construction as evidence: the value itself, or an
        /// element, payload or result that holds it.</summary>
        public IEnumerable<LetStatement> EvidenceLets(AstNode value) => value switch
        {
            IdentifierExpr when _typed.SymbolOf(value) is Symbol.Let { Statement: var let } => [let],
            ListExpr list => list.Elements.SelectMany(EvidenceLets),
            SomeExpr some => EvidenceLets(some.Value),
            IfExpr or MatchExpr or TableExpr => ResultFlow.Leaves(value).SelectMany(EvidenceLets),
            _ => [],
        };

        /// <summary>The unfinished <c>let</c> whose name is the whole value of
        /// <paramref name="let"/>, or null.</summary>
        private LetStatement? ChainedLet(LetStatement let, HashSet<LetStatement> unfinished) =>
            let.Value is IdentifierExpr && _typed.SymbolOf(let.Value) is Symbol.Let { Statement: var source }
            && !ReferenceEquals(source, let) && unfinished.Contains(source)
                ? source
                : null;

        /// <summary>The types the uses of <paramref name="names"/> give in
        /// this root, read as a <c>let</c>'s uses are (#1241, D12).</summary>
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

        /// <summary>The type a use of a name states for it, or null.</summary>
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
        private readonly TypedModule _typed = typer._typed;
        private BoundSite? _current;
        private readonly Dictionary<LambdaExpr, BoundType?> _lambdaHints = new(LambdaByReference.Instance);
        private readonly Dictionary<AstNode, BoundType> _foldAccumulators = new(ByReference.Instance);

        /// <summary>A <c>map</c> at a list slot: its callback's results are
        /// checked against the slot's element, so the call is that list.</summary>
        private readonly Dictionary<AstNode, BoundType> _mappedLists = new(ByReference.Instance);

        /// <summary>A generic union's row (#744, C5): the instantiation its
        /// values pin, which is the call's type, so the manifest names
        /// <c>Box&lt;long&gt;</c> for a creation entry too, which takes no
        /// state to read it from.</summary>
        private readonly Dictionary<AstNode, BoundType> _genericRowInstances = new(ByReference.Instance);

        private readonly HashSet<AstNode> _callTargets = new(ByReference.Instance);

        /// <summary>A seed lowered at the fold's slot: an integer literal, or
        /// a seed the list owner gives the slot
        /// (<see cref="NumericNarrowingAnalyzer.SeedTakesTheSlot"/>).</summary>
        private static bool SlotBuiltSeed(AstNode seed) =>
            ExpressionTypes.IsIntegerLiteralSeed(seed) || NumericNarrowingAnalyzer.SeedTakesTheSlot(seed);

        /// <summary>
        /// The type a <c>fold</c> accumulates at (#1083): the slot it fills,
        /// as the seed is lowered at it (<c>items.fold(0, …)</c> returned at
        /// <c>Decimal</c> accumulates at <c>Decimal</c>); with no slot, the seed's
        /// own type, and for an integer-literal seed an <c>Integer</c>, or a
        /// <c>Decimal</c> where the step over an <c>Integer</c> gives one. The
        /// fold's value is its accumulator.
        /// </summary>
        private BoundType? FoldAccumulator(CallExpr fold, AstNode seed, BoundType? expected, BoundType? receiver)
        {
            if (_analysis.FoldSlotOf(fold) is { } slot) return slot;
            // A seed the slot builds (a literal, a list literal, a List.Repeat)
            // is lowered at the slot; an alias slot takes the fold's result
            // through its conversion, so the fold accumulates at its base.
            if (expected is not null && SlotBuiltSeed(seed)
                && _analysis.ResolveBaseType(expected)?.Base.Type.Name is not ("Integer" or "Decimal" or "Rational"))
                return _analysis.ResolveBaseType(expected) is { AliasHops: > 0, Base: var unaliased } ? unaliased : expected;
            if (!ExpressionTypes.IsIntegerLiteralSeed(seed)) return _typed.TypeOf(seed);
            var integer = _analysis.BuiltInType("Integer", seed.Location);
            return _current is { } site
                   && IntrinsicCallSignatures.CollectionOperation("fold") is { } contract
                   && receiver is not null
                   && IntrinsicCallSignatures.ResolveCollectionReceiver(contract, receiver, _analysis)?.Element is { } element
                   && ExpressionTypes.FoldCallbackResult(
                       fold.Arguments, contract, integer, element, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                       is { Identity: BoundTypeIdentity.BuiltIn { Name: "Decimal" or "Rational" } } wider
                ? wider
                : integer;
        }
        private readonly Dictionary<LambdaExpr, BoundType> _lambdaResults = new(LambdaByReference.Instance);

        /// <summary>A variant of a generic union whose type arguments nothing
        /// pins, with the message of its hole.</summary>
        private readonly Dictionary<AstNode, string> _unpinnedVariants = new(ByReference.Instance);

        /// <summary>Color Color calls with two readings (TRULIC2130).</summary>
        private readonly HashSet<AstNode> _twoReadings = new(ByReference.Instance);
        private readonly record struct ReportedHole(AstNode Node, string? Message, string Code, bool BranchJoin = false);
        private readonly List<ReportedHole> _holes = [];
        private readonly HashSet<AstNode> _holeNodes = new(ByReference.Instance);

        /// <summary>Marks a node the walk could not type or resolve. A null
        /// message marks a cascade: the hole follows from another one and
        /// adds no diagnostic.</summary>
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

        /// <summary>A member with fields written without them, where a value
        /// is built. The help writes the payload by position for one field and
        /// by name for two or more (ADR-0013).</summary>
        private void PayloadHole(AstNode node, IReadOnlyList<FieldDecl> payload)
        {
            var spelled = TrulicExpressionFormatter.Format(node);
            var written = payload.Count == 1
                ? $"{spelled}(…)"
                : $"{spelled} {{ {string.Join(", ", payload.Select(f => $"{f.Name}: …"))} }}";
            Hole(node, $"`{spelled}` carries a payload, so it is no value on its own: write `{written}`");
        }

        /// <summary>Whether <paramref name="node"/> reads a field of a record
        /// this module declares whose written type names a declaration of a
        /// module this one does not import: the type's refusal is the one
        /// mistake (#1365).</summary>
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

        /// <summary>A refusal of a value whose type and slot are both known:
        /// a TRULIC2115 or TRULIC2147 there is no join refusal's cascade, nor
        /// the cause of one (§3.3.1, #1473).</summary>
        private void SlotHole(AstNode node, (string Code, string Message) refusal)
        {
            Hole(node, refusal.Message, refusal.Code);
            if (refusal.Code is DiagnosticCodes.ScalarSlotTypeMismatch or DiagnosticCodes.DeclaredTypeMismatch) _slotRefusals.Add(node);
        }

        private readonly HashSet<AstNode> _slotRefusals = new(ByReference.Instance);

        /// <summary>Whether the hole at <paramref name="node"/> refuses a value
        /// whose type and slot are both known (<see cref="SlotHole"/>).</summary>
        public bool IsSlotRefusal(AstNode node) => _slotRefusals.Contains(node);

        /// <summary>The maps whose keys or values have no common type: a slot
        /// refusal or a sibling refusal inside one does not cause it.</summary>
        private readonly HashSet<AstNode> _mapJoins = new(ByReference.Instance);

        /// <summary>The sibling refusals at a node after its hole's own: one
        /// argument can hold a pair for each type parameter, and a map or a
        /// result a pair for each type argument (#1473).</summary>
        private readonly Dictionary<AstNode, List<string>> _moreSiblingRefusals = new(ByReference.Instance);

        /// <summary>A TRULIC2093 at <paramref name="node"/>, beside any
        /// TRULIC2093 it already holds.</summary>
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

        /// <summary>The path <paramref name="operand"/> reads off the subject
        /// of an <c>is { … }</c> predicate (<c>Text</c>, <c>Value.Length</c>),
        /// or null when it reads anything else: a binder, a case, a value.</summary>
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

        /// <summary>A condition whose type is known and is not <c>Boolean</c>
        /// (an alias of it counts) is TRULIC2004 at the condition. An untyped
        /// one is already a hole of its own. The slot rule's TRULIC2115 for
        /// the same scalar (#1241) gives way to it, since this one names the
        /// clause.</summary>
        private void BooleanCondition(AstNode node, BoundType? type, string clause)
        {
            if (type is null
                || _analysis.ResolveBaseType(type)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: "Boolean" })
                return;
            var message = $"{char.ToUpperInvariant(clause[0])}{clause[1..]} must be a `Boolean`, but "
                + (clause == "an `if` condition" && ResultFlow.Branches(node)
                    ? $"this expression has the type `{type.Type.Format()}`"
                    : $"`{TrulicExpressionFormatter.Format(node)}` has the type `{type.Type.Format()}`");
            var misfit = _holes.FindIndex(hole => ReferenceEquals(hole.Node, node)
                && hole.Code == DiagnosticCodes.ScalarSlotTypeMismatch);
            if (misfit >= 0)
                _holes[misfit] = new(node, message, DiagnosticCodes.TypeMismatch);
            else
                Hole(node, message, DiagnosticCodes.TypeMismatch);
        }

        /// <summary>As <see cref="UnpinnedNotesFollow"/>, for the elements
        /// (or map values) <paramref name="elements"/> of one join. A map's
        /// own join refusal is no unpinned note and stays, and so does the
        /// note of an empty construction such as <c>Map { }</c>, which no
        /// peer types.</summary>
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

        /// <summary>A field's sibling refusal leaves its construction's
        /// instance unpinned, so a peer field's variant that nothing else pins
        /// (<c>One.Nada</c>) follows from that pair's one diagnostic (§3.3.1):
        /// its TRULIC2157 since <paramref name="start"/> becomes a cascade.</summary>
        private void UnpinnedNotesFollow(int start)
        {
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Message is { } message && _unpinnedVariants.TryGetValue(_holes[i].Node, out var note) && message == note)
                {
                    _holes[i] = _holes[i] with { Message = null };
                    _followers.Add(_holes[i].Node);
                }
        }

        /// <summary>Takes back the holes raised from <paramref name="start"/>
        /// up to <paramref name="end"/>: a result walked again at the join of
        /// its branch's results.</summary>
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

        /// <summary>Nodes left untyped under a cause reported above them,
        /// such as the binders of a field a subject does not declare.</summary>
        private readonly HashSet<AstNode> _followers = new(ByReference.Instance);

        /// <summary>The values that fill a payload field of a generic union's
        /// variant: no rule but <see cref="PayloadSlotMisfit"/> reads the
        /// instance's field.</summary>
        private readonly Dictionary<AstNode, string> _payloadSlots = new(ByReference.Instance);

        private HashSet<AstNode>? _writtenMapReceivers;

        /// <summary>Whether a name's type is missing because its binding's is:
        /// the binding is the cause.</summary>
        private bool Follows(AstNode node) => _typed.HasSiblingRefusalBelow(node, _analysis) || (_typed.SymbolOf(node) switch
        {
            Symbol.Let let => _holeNodes.Contains(let.Statement.Value) || _holeNodes.Contains(let.Statement),
            Symbol.ArmBinder binder => _holeNodes.Contains(binder.Binder) || _followers.Contains(binder.Binder),
            Symbol.LambdaParam parameter => _holeNodes.Contains(parameter.Lambda),
            // A parameter whose declared type names nothing: the undefined
            // type is the cause, and its own rule reports it.
            Symbol.Parameter { Name: var name } => _current is { } site
                && site.Types.TryGetValue(name, out var declared) && _analysis.BindType(declared) is null,
            // A transition's field (#744) the same way: its declared type.
            Symbol.Field { Name: var field } => _current is { } fieldSite
                && fieldSite.Types.TryGetValue(field, out var fieldType) && _analysis.BindType(fieldType) is null,
            _ => false,
        });

        /// <summary>Whether the results of the unread branch <paramref name="node"/> hold a
        /// construction refused for a sibling pair and disagree where it joins at its agreeing
        /// instance, so the control refuses the branch (§3.3.1, #1473); an empty result counts
        /// only where <paramref name="beside"/> lets it. It records only <see cref="DeferredUnread"/>.</summary>
        private bool JoinRefusedAtItsInstance(AstNode node, bool beside = false)
        {
            if (!ResultFlow.Branches(node) || typer._reach.Nested.Contains(Unwrap(node))) return false;
            if (Audit is { } audit) audit.Joins++;
            return JoinTypes(BranchResults(node), _typed.TypeOf, _typed, _analysis) is { } joined
                && joined.All(part => part.Value is not null || beside && Empty(part.Key)) && Agreed(joined) is null
                && Unread(node);
        }

        /// <summary>Whether <paramref name="node"/> is, or holds in a list, a
        /// <c>Some</c> or an open map, a value whose join its control refuses
        /// (<see cref="_ownJoinRefusals"/>).</summary>
        private bool HoldsAnOwnJoinRefusal(AstNode node) => _ownJoinRefusals.Contains(Unwrap(node)) || Unwrap(node) switch
        {
            SomeExpr some => HoldsAnOwnJoinRefusal(some.Value),
            ListExpr list => list.Elements.Any(HoldsAnOwnJoinRefusal),
            ConstructExpr map when OpenMap(map) => map.Assignments.Any(entry => HoldsAnOwnJoinRefusal(entry.Value)),
            _ => false,
        };

        /// <summary>Whether a field of <paramref name="construct"/> holds a join its control
        /// refuses; a field that is such a branch is recorded here. Where a field, or a value
        /// anywhere in it, has no type for a sibling refusal below it, or a shape's field that is
        /// such a branch has a result outside the list, <c>Option</c> or map it declares
        /// (<paramref name="declared"/>), the construction joins as before (§3.3.1): no field is
        /// recorded, and a refusal of such a branch from <paramref name="start"/> on follows.</summary>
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

        /// <summary>Whether <paramref name="value"/>, or a value anywhere in it, has no type, or one
        /// that names a type parameter, for a sibling refusal below it.</summary>
        private bool Typeless(AstNode value) => !HoldsAnOwnJoinRefusal(value) && _typed.RefusedInstance(value) is null
            && ((_typed.TypeOf(value) is not { } type || MentionsAParameter(type)) && _typed.HasSiblingRefusalBelow(value, _analysis)
                || AstWalk.Children(value).Any(Typeless));

        /// <summary>Whether each result of <paramref name="value"/> has a type of the list,
        /// <c>Option</c> or map that <paramref name="declared"/> is, where it is one.</summary>
        private bool Fits(AstNode value, BoundType declared)
        {
            var container = _analysis.ResolveBaseType(declared)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var name } } && name is "List" or "Option" or "Map" ? name : null;
            bool Each(AstNode result) => ResultFlow.Branches(Unwrap(result)) ? BranchResults(result).All(Each)
                : container is null || _typed.TypeOf(result) is { } type
                    && _analysis.ResolveBaseType(type)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var held } } && held == container;
            return Each(value);
        }

        /// <summary>The evidence a field gives: its type. Where a field holds a join its
        /// control refuses (<paramref name="asControl"/>), it gives none, but a shape's
        /// field that is that branch gives its <paramref name="declared"/> type, and a refused
        /// construction gives its first evidence, as in the control (§3.3.1).</summary>
        private BoundType? FieldEvidence(AstNode value, BoundType declared, bool asControl, bool shape = false) =>
            !asControl ? _typed.TypeOf(value) ?? (_instancesAsBefore.TryGetValue(Unwrap(value), out var before) ? before : null)
                : HoldsAnOwnJoinRefusal(value) ? (shape && ResultFlow.Branches(Unwrap(value)) && Fits(value, declared) ? declared : null)
                : _typed.TypeOf(value) ?? (_typed.RefusedInstance(value) is var (_, first) && !MentionsAParameter(first) ? first : null);

        /// <summary>The instances that constructions joined as their control would take where
        /// they join as before, as a field of a construction that does (§3.3.1).</summary>
        private readonly Dictionary<AstNode, BoundType> _instancesAsBefore = new(ByReference.Instance);

        /// <summary>The instance <paramref name="construct"/> takes from its fields' own types,
        /// as before: none where a parameter is left unpinned, pinned only by evidence that names
        /// a parameter, or pinned by two types.</summary>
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

        /// <summary>Where <paramref name="asControl"/>, every refusal from <paramref name="start"/> on,
        /// but a sibling pair's or a slot's, follows, and the unpinned <paramref name="note"/> stands as
        /// in the control (§3.3.1).</summary>
        private void UnpinnedAsItsControl(ConstructExpr construct, int start, bool asControl, Func<string> note)
        {
            if (!asControl) return;
            _unpinnedVariants[construct] = note();
            _ownJoinRefusals.Add(construct);
            for (var i = start; i < _holes.Count; i++)
                if (_holes[i].Code != DiagnosticCodes.DistinctAliasMixing && !_slotRefusals.Contains(_holes[i].Node))
                    _followers.Add((_holes[i] = _holes[i] with { Message = null }).Node);
        }

        /// <summary>Whether no read gives <paramref name="merge"/> its type; a member read off it
        /// does. Until the reads of the root are known a merge a read may type counts as read,
        /// and the root is typed again once they are.</summary>
        private bool Unread(AstNode merge)
        {
            if (typer._reach.Received.Contains(Unwrap(merge))) return false;
            if (typer._readsKnown) return !_typed.IsReadMerge(merge);
            if (!typer._reach.Named.Contains(Unwrap(merge))) return true;
            DeferredUnread = true;
            return false;
        }

        /// <summary>The merges a read may type, those of a <c>let</c> the root names
        /// (<see cref="PinUnfinishedLets"/>); the values a member is read straight
        /// off: the object of a member read that is no method's receiver, and what such
        /// a value holds as a merge's result or in a field or an entry, bare or in a
        /// list, a <c>Some</c>, a map or another construction; and the nodes both in a
        /// construction's field and in a merge's result, which join as before (§3.3.1).</summary>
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

        /// <summary>Whether the walk took a merge as read only because the
        /// reads of the root were not known yet.</summary>
        public bool DeferredUnread { get; private set; }

        /// <summary>Whether a bare name stands for a type where a value goes.</summary>
        private bool NamesAType(AstNode node) =>
            node is IdentifierExpr { Name: var name }
            && _typed.SymbolOf(node) switch
            {
                Symbol.BuiltIn => true,
                Symbol.Declaration declaration => typer.FunctionNamed(declaration.Module, declaration.Name) is null,
                _ => false,
            }
            && _analysis.BindType(TypeRef.Simple(name, node.Location)) is not null;

        /// <summary>Whether <paramref name="node"/> reads a member by its old
        /// spelling (<c>Items.length</c>, #1249): the spelling rule reports it
        /// once, with the fix, so no hole stands beneath it.</summary>
        private static bool ReadsAnOldSpelling(AstNode node) => node switch
        {
            QualifiedIdentifierExpr path => path.Parts.Skip(1).Any(part => MemberSpellings.CurrentOf(part) is not null),
            MemberAccessExpr member => MemberSpellings.CurrentOf(member.MemberName) is not null,
            _ => false,
        };

        /// <summary>Every node the walk could not type, and whether it is a
        /// cascade: one that reports nothing of its own, or one with a hole
        /// beneath it that is the cause.</summary>
        public IEnumerable<(AstNode Node, bool Cascade)> Holes() =>
            _holes.Select(hole => (hole.Node, hole.Message is null || CausedBeneath(hole.Node)));

        /// <summary>One diagnostic for each cause: a hole with another hole
        /// inside it follows from that one.</summary>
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

        /// <summary>Whether the hole at <paramref name="node"/> refuses a
        /// value of another declaration (<see cref="DeclaredSlotMisfit"/>).</summary>
        public bool RefusesAsAnotherDeclaration(AstNode node) => _declarationHoles.Contains(node);

        /// <summary>Whether the hole at <paramref name="node"/> is caused by
        /// nothing outside it: a pattern no reading of the arm makes
        /// legal.</summary>
        public bool IsItsOwnCause(AstNode node) => _ownCauses.Contains(node) || _evidenceRefusals.Contains(node);

        /// <summary>The arguments whose evidence holds a sibling pair: only
        /// the argument and the evidence before it cause the refusal, so a
        /// rule's error elsewhere in the root does not hide it (#1473).</summary>
        private readonly HashSet<AstNode> _evidenceRefusals = new(ByReference.Instance);

        private readonly HashSet<AstNode> _ownCauses = new(ByReference.Instance);

        private readonly HashSet<AstNode> _declarationHoles = new(ByReference.Instance);

        private void DeclarationHole(AstNode node, (string Code, string Message) refusal)
        {
            if (_holeNodes.Contains(node)) return;
            Hole(node, refusal.Message, refusal.Code);
            _declarationHoles.Add(node);
        }

        /// <summary>Takes back the declaration holes of the results and items
        /// <paramref name="holder"/> holds (<see cref="Typer.Holds"/>).</summary>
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

        /// <summary>Whether a hole beneath <paramref name="node"/> causes its
        /// own: for a map whose parts have no common type, only a refusal that
        /// is neither a slot refusal nor a sibling refusal does.</summary>
        private bool CausedBeneath(AstNode node) =>
            AstWalk.Children(node).Any(_mapJoins.Contains(node) || _ownJoinRefusals.Contains(node) ? JoinCauseBeneath : HoleBeneath);

        /// <summary>The values of the `let` statements walked so far.</summary>
        private readonly HashSet<AstNode> _letValues = new(ByReference.Instance);

        /// <summary>The branches and constructions whose refusal is their
        /// control's, beside a sibling refusal beneath them (§3.3.1).</summary>
        private readonly HashSet<AstNode> _ownJoinRefusals = new(ByReference.Instance);

        /// <summary>Whether a merge at or below <paramref name="node"/> has
        /// results that each type and no common type.</summary>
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
                // A body's trailing expression is its implicit return, so it
                // fills the return slot as a `return` does.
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

        /// <summary>
        /// Gives the name of an unannotated <paramref name="let"/> the type the
        /// pass gave it, in the sites from <paramref name="next"/> on, where the
        /// syntax alone reads a generic declaration without its type arguments
        /// (<c>List&lt;Box&gt;</c> for <c>[Box { V: n }]</c>): a <c>let</c>
        /// takes the type of its value (§3.15.3).
        /// </summary>
        private void ScopeLet(LetStatement let, AstNode? next)
        {
            // A `let` has no site of its own; its value stands in the scope after the one before.
            if (next is LetStatement following) next = following.Value;
            if (next is null || let.TypeAnnotation is not null && !ReferenceEquals(let, typer._unannotated)
                || sites.FindSyntactic(next) is not { } before)
                return;
            var syntactic = before.Types.TryGetValue(let.Name, out var read) ? read : null;
            // A value that reads a retyped `let` reads it at its type.
            var reread = ReadsARetypedLet(let.Value);
            if (reread && sites.Reinferred(let) is { } again) syntactic = again;
            var recorded = _typed.TypeOf(let);
            var refused = HoldsARefusedConstruction(let.Value, throughMaps: false);
            // A map keeps the type its parts have alone for a later use (§3.3.1), so a
            // name over one that holds a refused construction keeps its syntax's type.
            var inAMap = !refused && HoldsARefusedConstruction(let.Value);
            // A branch or a list the syntax gives no type, such as one with an empty list or one
            // that joins an annotated name with a bare construction, takes the pass's.
            if (syntactic is null
                    ? pins.ContainsKey(let) || !(ResultFlow.Branches(let.Value) || let.Value is ListExpr)
                      || !refused && (recorded is not { TypeArguments.Count: > 0 } || UnfinishedWithin(recorded))
                    : _analysis.BindType(syntactic) is not { } bound || !UnfinishedWithin(bound))
            {
                if (reread && !(sites.Lets.TryGetValue((let.Location, let.Name), out var earlier) && sites.SameScopeType(earlier, syntactic)))
                    sites.Retype(let, syntactic);
                return;
            }
            // A value the pass leaves without a type for a name it reads has none either.
            var type = _untyped.Contains(let.Value) ? null
                // A `let` a use types keeps the scope its syntax reads (§3.3.1).
                : pins.ContainsKey(let) ? syntactic
                // A value that holds a construction refused for a sibling pair, at any depth outside
                // a map, has none, as a bare one has (§3.3.1), unless the pass gives it no type, or a
                // slot reads it and the pass gives it an instance (6A, option 1).
                : refused ? (recorded is null ? syntactic
                    : typer._readRefused.Contains(let) && !UnfinishedWithin(recorded) ? recorded.Type : null)
                : inAMap ? syntactic
                : recorded is not null && !UnfinishedWithin(recorded) ? recorded.Type
                // A value with a type argument nothing pins is the one mistake;
                // its name has no type to judge a use by (§3.15.3). A list,
                // option or map that holds such a value keeps its own type; a
                // map whose own parts disagree is such a value itself.
                : UnpinnedBeneath(let.Value) ? (IsBuiltInContainer(syntactic ?? recorded?.Type)
                    && !ResultFlow.Leaves(let.Value).Any(_unpinnedVariants.ContainsKey) ? Holder(let) : null)
                : syntactic;
            TypeRef? Holder(LetStatement holder)
            {
                _unpinnedHolders.Add(holder);
                return syntactic;
            }
            // Such a name keeps the partial type for what does not depend on the
            // open argument, and its reads have none (§3.15.3).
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

        /// <summary>Whether <paramref name="type"/> is a <c>List</c>, <c>Option</c>,
        /// <c>Map</c>, <c>Set</c> or <c>Result</c>, with or without its type
        /// arguments.</summary>
        private bool IsBuiltInContainer(TypeRef? type) =>
            type is not null && _analysis.BindType(type) is { } bound
            && ExpressionTypes.BuiltInBaseName(bound, _analysis) is "List" or "Option" or "Map" or "Set" or "Result";

        /// <summary>Each <c>let</c> that has no type in this round: a read of it has
        /// none, nor has a value over it that its open type argument reaches.</summary>
        private readonly HashSet<LetStatement> _typeless = new(ByReference.Instance);

        /// <summary>Each <c>let</c> over a list, option or map that holds a value with a
        /// type argument nothing pins: it keeps its type, and a construction's
        /// parameter that only a field over its name gives evidence for follows
        /// from that value's hole (<see cref="Unfollowed"/>).</summary>
        private readonly HashSet<LetStatement> _unpinnedHolders = new(ByReference.Instance);

        /// <summary>Each node the pass leaves without a type because it reads a
        /// <c>let</c> in <see cref="_typeless"/> where that open argument reaches it.</summary>
        private readonly HashSet<AstNode> _untyped = new(ByReference.Instance);

        /// <summary>Whether <paramref name="node"/>, of <paramref name="type"/>, has no type
        /// because of a <c>let</c> with none: a read of the name, of a callback parameter
        /// or binder over it, or a value over one of those whose own type is open.</summary>
        private bool Untyped(AstNode node, BoundType? type) => _typeless.Count > 0 && _typed.SymbolOf(node) switch
        {
            Symbol.Let { Statement: var let } when node is IdentifierExpr => _typeless.Contains(let),
            Symbol.LambdaParam { Lambda: var lambda } when node is IdentifierExpr => _untyped.Contains(lambda),
            Symbol.ArmBinder { Binder: var binder } when node is IdentifierExpr => _untyped.Contains(binder),
            _ => (type is null || UnfinishedWithin(type))
                && (AstWalk.Children(node).Any(_untyped.Contains)
                    || node is CallExpr { Target: MemberAccessExpr { Object: var receiver } } && _untyped.Contains(receiver)),
        };

        /// <summary>Whether a slot reads a <c>let</c> over a refused construction
        /// that has no type, directly or through a <c>let</c> over its name, so the
        /// root is typed again with its type.</summary>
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

        /// <summary>Whether <paramref name="node"/> reads a <c>let</c> the pass retyped.</summary>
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
                    // A value over a `let` that has no type has none either, and
                    // no use gives it one (§3.15.3).
                    // So does a map whose join is refused where its refused
                    // constructions join, which keeps only the type its parts
                    // have alone, read from their syntax, for a later use.
                    if (annotation is null && pin is null
                        && (value is null || Unfinished(value)
                            || let.Value is ConstructExpr refusedMap && _ownJoinRefusals.Contains(refusedMap) && UnfinishedWithin(value))
                        && let.Value is not ConstructExpr { Bare: true } && !_untyped.Contains(let.Value))
                        _unfinishedLets.Add(let);
                    // A list of refused constructions that the syntax alone
                    // types (`List<Quad>`), or a branch whose results hold
                    // them, also inside a list or a `Some`, stays as it is,
                    // but a read of it gives it its type, so it has no join
                    // (§3.3.1).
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
                    // An alias's own rejection is a name with no value
                    // declaration behind it (#751): the clause's channels,
                    // not the scope, say what it is.
                    var namesAliasRejection = typer.NamesAliasRejection(reject.Error);
                    if (namesAliasRejection)
                        typer.Target(reject.Error);
                    // A `reject` that spells a rejection, whatever it names,
                    // is the rejection rules' to judge, read as the contract
                    // validator reads it (a chained application too); a value
                    // such as `Code.Variants.Low.Text + "x"` spells none.
                    if (RejectionForms.ResolveNamed(reject.Error) is not null)
                        for (AstNode? head = reject.Error; head is not null; head = (head as CallExpr)?.Target)
                            _typed.RecordRejectionHead(head.Location);
                    var readsValue = reject.Error is IdentifierExpr valueName
                        && TransitionRejections.IsValue(env.GetValueOrDefault(valueName.Name), valueName.Name)
                        || ReadsAField(reject.Error, env);
                    Value(reject.Error, env, readsValue ? null : typer.RejectSlot(reject.Error));
                    // An owned rejection has an opaque identity, as a check's
                    // head does, even when its clause names another owner.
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

            if (expected is null && typer._rootSlots.TryGetValue(node, out var rootSlot))
                expected = rootSlot;
            // Under a reader's pin, a generic construction refused for a sibling
            // pair is walked at the slot a peer gives it, else as when unread:
            // the reader's slot is not its slot (§3.3.1).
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
            // The row rules judge a constant container whole: its payload
            // and its elements are theirs too.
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
                if (node is ItExpr && SubjectApplicationLowerer.AppliedFunction(node, rowOwner) is { } applied)
                    _typed.RecordSymbol(node, new Symbol.Declaration(typer._module.Name, applied.Name));
                if (node is IdentifierExpr or QualifiedIdentifierExpr)
                {
                    if (typer.Resolve(node, env, _current, expected) is { } symbol)
                    {
                        _typed.RecordSymbol(node, symbol);
                        if (node is IdentifierExpr { Name: var spelled }
                            && typer.SubjectMemberReading(spelled, symbol, expected) is { Variant: { } both, Fits: true })
                            Hole(node,
                                $"`{spelled}` has two readings here: the member `{spelled}` of the result, and the case "
                                + $"`{both.Owner.Type.Name}.{spelled}`; write `{both.Owner.Type.Name}.{spelled}` for the case",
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
                    // The slot's instance, when the slot is one of this
                    // declaration; else the one the fields pin.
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
                    // A field's `Some` or branch that an earlier round typed as
                    // the field's parameter, its `let` not yet pinned, is read
                    // again from its parts, not from that record (#1473).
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
                    if (node is CallExpr call && type is not null && GenericVariant(call) is { Owner.TypeArguments.Count: 0 } inferred)
                        RecheckPayload(call, inferred, type, env);
                }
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
                // A `Some` or list around a branch whose join its control
                // refuses has no type, as in the control (§3.3.1).
                if (type is not null && expected is null && node is SomeExpr or ListExpr && HoldsAnOwnJoinRefusal(node))
                    type = null;
                // A list or map whose element holds a refused pair: a fieldless
                // case beside it that nothing else pins follows from that pair.
                if (node switch
                    {
                        ListExpr list => list.Elements,
                        ConstructExpr entries when OpenMap(entries) => entries.Assignments.Select(entry => entry.Value).ToList(),
                        _ => null,
                    } is { } elements && elements.Any(element => _typed.HasSiblingRefusalBelow(element, _analysis)))
                    UnpinnedNotesWithin(elements);
                // A slot reads a `let` over a map whose join is refused at the
                // type that slot pins (§3.3.1).
                if (expected is not null && _typed.LetReadBy(node) is { } pinnedMap && _ownJoinRefusals.Contains(pinnedMap.Value))
                    type = _typed.TypeOf(pinnedMap);
                if (_typed.LetReadBy(node) is { } binding && _typed.TypeOf(binding) is null
                    && _typed.HasSiblingRefusalBelow(binding.Value, _analysis))
                    type = null;
                // A guarded `Option` read where its payload is wanted is the
                // payload (#1360).
                // A later round reads the read's recorded type, which is
                // already the payload, so it decides from the `Option` again.
                type = OptionSource(node, type);
                var payload = Narrowed(node, type, expected);
                _typed.RecordUnwrap(node, payload is not null);
                if (payload is not null)
                {
                    typer._narrowedFrom[node] = type!;
                    type = payload;
                }
                // A bare variant at a slot whose union does not declare it is
                // TRULIC2099's refusal; it is Error here, so no rule refuses
                // it a second time.
                var foreign = type is not null && ForeignBareVariant(node, expected);
                if (foreign) type = null;
                // A member read off a case types only where each member types
                // on the value before it, so a later `.Text` hides no member
                // the case lacks (TRULIC2123, the member rule's), no intrinsic
                // that does not type, and no type argument nothing pins.
                // A rejection's head is the rejection rules'.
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
                // A map whose join is refused reports it also where it keeps
                // the type its parts have alone.
                else if ((type is null || _mapJoins.Contains(node)) && _unpinnedVariants.TryGetValue(node, out var unpinned))
                {
                    // A generic row's state that pins nothing is the row's
                    // refusal (TRULIC2145, raised at the row); a hole here
                    // would stand beneath it and hide it. A construction over a
                    // name with no type follows from that name's hole (§3.15.3).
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
                // A branch whose join its control refuses lands result by result at
                // a payload field, as at a shape's field (§3.3.1).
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
                    // A value its slot's type does not take (#744 with
                    // #1241, D16): a reader that weighs two readings of a
                    // name asks where one of them does not fit.
                    if (expected is not null && type is not null && !typer._pathValues.Contains(node))
                        _typed.RecordMisfit(node, expected);
                }
                if (typer._conditions.TryGetValue(node, out var clause)) BooleanCondition(node, type, clause);
                if (node is BinaryExpr binary)
                    OperandReads(binary);
                // A row's `==` expectation whose results join without the
                // slot is the equality rule's, results and items included;
                // one whose branches share no type keeps their refusals.
                if (typer._equalityComparisons.Contains(node) && Results([node], node) is not null)
                    RetractDeclarationHolesHeldBy(node);
                return type;
            }
            finally
            {
                _current = outer;
            }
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

        /// <summary>Marks <paramref name="left"/> or <paramref name="right"/>
        /// to stay an <c>Option</c> when it is a guarded read and the other
        /// operand is <c>None</c>, a <c>Some(…)</c> or another <c>Option</c>
        /// that no guard narrows.</summary>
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

        /// <summary><paramref name="node"/> and every node beneath it.</summary>
        private static IEnumerable<AstNode> WithinReceiver(AstNode node) =>
            AstWalk.Children(node).SelectMany(WithinReceiver).Prepend(node);

        /// <summary>The type of <paramref name="node"/> without recording it,
        /// for a choice that depends on it.</summary>
        private BoundType? Peek(AstNode node) =>
            _current is { } site
                ? ExpressionTypes.Synthesize(node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                : null;

        /// <summary>
        /// The payload type of a read that a guard proves holds a value
        /// (<see cref="OptionPresence"/>, #1360), where a payload is wanted: a
        /// slot of another type, an operand, or the receiver of a member the
        /// <c>Option</c> does not declare. Null where the read stays the
        /// <c>Option</c>: an <c>Option</c> slot, and a place no slot types,
        /// such as an unannotated <c>let</c>, a list element or a table input.
        /// </summary>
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

        /// <summary>The payload of an <c>Option</c> itself; null for any
        /// other type, an alias over an <c>Option</c> included.</summary>
        private BoundType? OwnOptionPayload(BoundType type) =>
            _analysis.ResolveBaseType(type) is
                { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: "Option" }, TypeArguments: [var payload] } }
                ? payload
                : null;

        /// <summary>An operand of arithmetic or an ordering reads through each
        /// alias it holds to the built-in scalar the operator takes (#1241,
        /// review B1). The table records that read as the operand's
        /// conversion at the scalar, so the emitter spells it from the table.
        /// Two operands of one alias that are ordered keep the alias's own
        /// ordering, so neither reads through; an operand checked at a slot
        /// keeps that slot's conversion.</summary>
        private void OperandReads(BinaryExpr binary)
        {
            if (binary.Operator is "==" or "!=" or "&&" or "||" or "and" or "or") return;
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

        /// <summary>A construction of a generic shape or entity that spells
        /// no type arguments: its declaration and type parameters. Null for
        /// any other node.</summary>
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

        /// <summary>
        /// <c>{ Field: … }</c> (#1241, D14): the shape or entity its slot
        /// states. A union slot names no case, and no slot names no type, so
        /// each is a hole at the brace that names the spelling to write. A
        /// later use does not type it.
        /// </summary>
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
                    : $"`{{ … }}` builds a shape or an entity, and this slot is `{expected.Type.Format()}`")
                + ": write "
                + (shapes.Count == 1 ? $"`{shapes[0]} {{ … }}`" : "the type before the brace, `Name { … }`");
            return null;
        }

        /// <summary>
        /// The instance of a generic shape or entity a construction builds
        /// (#1241, D2): the one its fields' values pin. The fields are walked
        /// first against no slot; once every type parameter is pinned they are
        /// walked again against the instance's fields, so a <c>None</c> or a
        /// <c>[]</c> beside them takes its type there. A type parameter
        /// nothing pins is a hole at the construction that names it and the
        /// spelling to write, and what its fields could not type follows from
        /// it. A later use of a <c>let</c> over the construction pins it as a
        /// slot does.
        /// </summary>
        private BoundType? InstantiatedConstruct(
            ConstructExpr construct,
            (string Module, string Name, IReadOnlyList<string> Parameters, BoundType Owner) generic,
            ImmutableDictionary<string, Symbol> env,
            BoundType? expected)
        {
            var start = _holes.Count;
            var fields = _analysis.ConstructFields(construct.Type);
            // A field at a type parameter has no written slot while the fields
            // infer the instance, nor after one of them does (§3.3.1).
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
            // A field walked against its declared type types a hole as the
            // parameter itself (`None` at `Option<T>`), which pins nothing; nor
            // does a value that holds a generic its own hole leaves without its
            // arguments (`[Opt2.Nil]`, `List<Opt2>`), which no host type spells.
            // A construction refused for a sibling pair keeps its partial
            // instance (`List<Quad>`): that refusal is the one diagnostic.
            var siblingRefusal = construct.Assignments.Any(assignment => _typed.HasSiblingRefusalBelow(assignment.Value, _analysis));
            foreach (var parameter in bindings.Where(binding => siblingRefusal ? MentionsAParameter(binding.Value[0]) : UnfinishedWithin(binding.Value[0]))
                         .Select(binding => binding.Key).ToList())
                bindings.Remove(parameter);
            // A sibling refusal in a field is that pair's one diagnostic: with no
            // instance pinned, the construction adds no TRULIC2157 of its own.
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
            // A slot refusal beside a merge whose results have no common type
            // is no follower of the parameter that merge leaves unpinned: the
            // join refusal does not cause it (§3.3.1, #1473).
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
                // The instance one field infers is no target for its peers
                // (§3.3.1): the fields marked above are judged again as with no
                // slot, so a merge or repeated evidence there stays refused.
                Children(construct, env, instance, expected);
                return instance;
            }
            UninferredConstructions[construct] = [.. ParameterisedFields(construct.Assignments, fields)];
            _unpinnedVariants[construct] = Unpinned();
            return null;
        }

        /// <summary><c>Map { … }</c>: a map literal that spells no type
        /// arguments (#1241, D11).</summary>
        internal static bool OpenMap(ConstructExpr construct) =>
            construct.Type is { Name: "Map", TypeArgs.Count: 0 }
            && construct.Assignments.All(assignment => assignment.IsMapEntry);

        /// <summary>
        /// The instance a map literal that spells no type arguments builds:
        /// the slot's map, or else the join of its keys and of its values.
        /// An empty map that no slot types waits for a use of its <c>let</c>
        /// (<see cref="UseType"/>); keys or values with no common type are
        /// one hole at the literal.
        /// </summary>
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
            // A key or a value with no type is its own hole; a construction
            // refused for a sibling pair joins at its agreeing instance, but
            // the map records only the type its parts have on their own, for
            // a later use and a read; an outer join reads its joined instance
            // (§3.3.1, #1473).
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
                    $"the {what} of this map are {string.Join(" and ", distinct.Take(2).Select(type => $"`{type.Type.Format()}`"))}, "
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

        /// <summary>The parameters of <paramref name="missing"/> that no field over a
        /// name with no type gives evidence for: those follow from that name's hole
        /// (§3.15.3). When every one does, <paramref name="construct"/> has no type
        /// either, its holders follow too, and all of <paramref name="missing"/> stay.</summary>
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

        /// <summary>
        /// The variant of a generic union a brace construction names
        /// (<c>Full { V: 2 }</c>, <c>Pair.Both { X: 1, Y: "x" }</c>); null for
        /// any other construction. A bare name a shape or an entity declares
        /// builds that declaration.
        /// </summary>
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

        /// <summary>
        /// The instance of a generic union a brace construction of one of its
        /// variants builds (#1241, D2), as for the call form
        /// (<see cref="InstantiatedVariant"/>): the one its slot names, else
        /// the one its fields' values pin, read by field name. Once the
        /// instance is known its fields are walked against the instance's
        /// payload, so a value of another type is that slot's refusal.
        /// </summary>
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
                // A payload field at a type parameter has no written slot while
                // the fields infer the instance, nor after (§3.3.1).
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

        /// <summary>The field values of a brace construction of a generic
        /// union's variant, each at its payload field of
        /// <paramref name="instance"/>. A fixed field uses its declared slot
        /// while the instance is still open (§3.3.1).</summary>
        private void BraceVariantFields(
            ConstructExpr construct, Symbol.Variant variant, ImmutableDictionary<string, Symbol> env,
            IReadOnlyList<FieldDecl>? payload, BoundType? instance,
            Func<FieldAssignment, bool>? only = null)
        {
            if (only is null) _typed.RecordType(construct.Type, instance);
            var variantName = $"{(instance ?? variant.Owner).Type.Name}.{variant.Name}";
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

        /// <summary>
        /// The arguments of a call-form variant of a generic union whose
        /// instance its arguments pinned, judged again at that instance's
        /// fields (Codex P1): a type parameter is pinned by its first use,
        /// so a later argument that gives it another type is refused at that
        /// argument, as the brace form and a construction refuse it.
        /// </summary>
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
                // Positional calls with several fields are refused. Keep an unslotted
                // Integer literal available to the range check in that refused call.
                if (payload.Count > 1 && _typed.SlotAt(argument) is null
                    && ExpressionTypes.IsIntegerLiteralSeed(argument)
                    && ConversionLattice.Between(given, slot, _analysis) is not null)
                    continue;
                _payloadSlots[argument] = $"payload field '{payload[i].Name}' of variant "
                    + $"'{instance.Type.Name}.{variant.Name}' at `{instance.Type.Format()}`, the instance its arguments pin";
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

        /// <summary>The variant of a generic union that a value or a
        /// construction names; null for any other node.</summary>
        private Symbol.Variant? GenericVariant(AstNode node) =>
            (node switch
            {
                IdentifierExpr or QualifiedIdentifierExpr => _typed.SymbolOf(node),
                CallExpr { Target: (IdentifierExpr or QualifiedIdentifierExpr) and var target } => _typed.SymbolOf(target),
                _ => null,
            }) is Symbol.Variant variant && _analysis.GenericUnionOf(variant.Owner) is not null
                ? variant
                : null;

        /// <summary>
        /// The instance of a generic union a variant builds (#1241, D2): the
        /// one its spelling or its slot names, else the one its payload pins.
        /// A type argument nothing pins is a hole at the variant that names
        /// the parameter and the spelling to write.
        /// </summary>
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
            // A `map` at a list slot is a list of the slot's element when its
            // callback's result fills that element, and of the result's own
            // type otherwise, which the slot's rule then refuses.
            if (node is CallExpr map && _mappedLists.TryGetValue(map, out var mapped))
            {
                if (map.Arguments.OfType<LambdaExpr>().FirstOrDefault() is not { } mapper
                    || _typed.TypeOf(mapper.Body) is not { } produced
                    || mapped.TypeArguments is not [var element]
                    || _analysis.ValueFitsSlot(produced, element)
                    || LiteralShaped(mapper.Body))
                    return mapped;
                // The emitter writes such a callback as it is and converts
                // the list the call returns, so the call is the landing and no
                // part of the callback's result is one.
                RecordMappedResults(mapper.Body);
                return _analysis.BuiltInType("List", [produced], map.Location);
            }
            if (SubjectApplicationLowerer.AppliedFunction(node, rowOwner) is { } subject)
                return _analysis.BindType(subject.ReturnType);
            if (node is LambdaExpr lambda)
                return _typed.TryGetLambdaParameter(lambda, out var parameter) && parameter is not null
                       && _typed.TypeOf(lambda.Body) is { } body
                    ? _analysis.BuiltInType("Func", [parameter, body], lambda.Location)
                    : null;
            if (node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.LambdaParam { Lambda: var lambdaOf }
                && _typed.TryGetLambdaParameter(lambdaOf, out var parameterType) && parameterType is not null)
                return parameterType;
            if (ExpressionTypes.AsNumericLiteral(node) is { } number && expected is not null
                && _analysis.ResolveBaseType(expected)?.Base is { Identity: BoundTypeIdentity.BuiltIn { Name: var numeric } } numericType
                && ExpressionTypes.LiteralSpellsBase(number, numeric))
                return _analysis.Relocate(numericType, node.Location);
            if (node is LiteralExpr { Kind: LiteralKind.String } text && expected is not null
                && _analysis.ResolveBaseType(expected) is { AliasHops: 0, Base.Identity: BoundTypeIdentity.BuiltIn { Name: var scalar } }
                && ExpressionTypes.LiteralSpellsBase(text, scalar)
                // A text that names no value of the scalar stays a String, and
                // the slot's rule refuses it with the text's reason.
                && ScalarLiteralTextRules.Check(scalar, text.RawValue, "", text.Location) is null)
                return expected;
            // A list literal at a `Bytes` slot is the byte string it builds.
            if (node is ListExpr && expected is not null && IsBuiltIn(expected, "Bytes"))
                return expected;
            if (GenericVariant(node) is { } generic)
                return InstantiatedVariant(node, generic, expected);
            // A Color Color call that a function answers too is TRULIC2130's
            // refusal; it has no one type, so no slot rule judges it again.
            if (node is CallExpr { Target: QualifiedIdentifierExpr { Parts.Count: 2 } colorColor }
                && _current is { } callSite && callSite.Types.TryGetValue(colorColor.Parts[0], out var headType)
                && ColorColorCalls.TwoReadings(colorColor, headType, _analysis) != ColorColorCalls.StaticMember.None)
            {
                _twoReadings.Add(node);
                return null;
            }
            if (InstantiatedBinding(node) is { } instantiated)
                return instantiated;
            // A target that builds a state is a value of the state's union,
            // whatever function shares its head's name (#744; Codex
            // 4408041126): the spelling's synthesis below reads the function.
            if (node is CallExpr { Target: IdentifierExpr built } && typer._targetCalls.ContainsKey(built)
                && _typed.SymbolOf(built) is Symbol.Variant state)
                return _analysis.Relocate(state.Owner, node.Location);
            // A name an arm's pattern binds holds the type its pattern slot
            // gave it, read where the case's union declares its payload; the
            // site's name-keyed scope may spell that type as a namesake here.
            if (node is IdentifierExpr && _typed.SymbolOf(node) is Symbol.ArmBinder { Binder: var armBinder }
                && _typed.TypeOf(armBinder) is { } armType)
                return armType;
            // A branch whose results hold a construction refused for a sibling
            // pair joins them as its control does; its syntax alone gives no
            // type (`Quad`) to stand in for that join (§3.3.1, #1473).
            if ((node is TableExpr || node is MatchExpr or IfExpr && !Statements(node)) && expected is null
                && JoinTypeOf(ResultFlow.Leaves(node)) is not null)
                return ResultJoin(node);
            if (_current is { } site
                && ExpressionTypes.Synthesize(
                    node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders) is { } bound)
                return bound;
            if (_current is null
                && ExpressionTypes.Synthesize(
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
                    ExpressionTypes.Synthesize(
                        node, new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis),
                IdentifierExpr or QualifiedIdentifierExpr when _typed.SymbolOf(node) is { } symbol => SymbolType(symbol, node),
                CallExpr { Target: IdentifierExpr or QualifiedIdentifierExpr } call
                    when _typed.SymbolOf(call.Target) is Symbol.Variant variant => _analysis.Relocate(variant.Owner, call.Location),
                CallExpr { Target: QualifiedIdentifierExpr { Parts: var path } } call
                    when _typed.SymbolOf(call.Target) is Symbol.Member { Owner: { } receiver } => MemberCall(call, receiver, path[^1]),
                CallExpr { Target: MemberAccessExpr member } call when ReceiverCallResult(call, member) is { } result => result,
                // A function that rejects, called on a value (`n.Risky()`): its
                // success type, as the call on a path's value already reads it.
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
                    && (_analysis.MemberTypeOf(objectType, access.MemberName) ?? ExpressionTypes.AliasValue(objectType, access.MemberName, _analysis)) is { } read =>
                    read,
                MemberAccessExpr or QualifiedIdentifierExpr when _current is { } declaredSite
                    && ExpressionTypes.TypeNameOf(node, declaredSite.Scope, _analysis) is { } declared
                    && _analysis.BindType(TypeRef.Simple(declared, node.Location)) is { } named
                    && !ExpressionTypes.OpenContainer(named) => named,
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

        /// <summary>A user function called on its first argument
        /// (<c>x.F(…)</c>) whose receiver fills the first parameter by the
        /// lattice: a trait view or an alias's base, as well as the type
        /// itself.</summary>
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

        /// <summary>A member read on a path's value whose owner the table
        /// knows: an intrinsic member such as <c>Length</c>.</summary>
        private BoundType? MemberRead(BoundType owner, string member, AstNode node)
        {
            var receiver = new IdentifierExpr("__receiver", node.Location);
            _typed.RecordTransient(receiver, owner);
            try
            {
                return ExpressionTypes.Synthesize(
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

        /// <summary>A call of <paramref name="member"/> on a path's value,
        /// read as the member call it is with the receiver's recorded
        /// type.</summary>
        private BoundType? MemberCall(CallExpr call, BoundType receiverType, string member)
        {
            var receiver = new IdentifierExpr("__receiver", call.Location);
            _typed.RecordTransient(receiver, receiverType);
            try
            {
                var reading = new CallExpr(new MemberAccessExpr(receiver, member, call.Location), call.Arguments, call.Location);
                return (_current is { } site
                    ? ExpressionTypes.Synthesize(reading, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                    : null) ?? RejectingReceiverCall(call, receiverType, member);
            }
            finally
            {
                _typed.ForgetTransient(receiver);
            }
        }

        /// <summary>A function that rejects, called on its first argument
        /// (<c>n.Risky()</c>): its success type, as a direct call's.</summary>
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

        /// <summary>The type the results of a branch no slot types meet at
        /// (<see cref="Join"/>, recorded with the first result that disagrees
        /// where there is none), else their common type
        /// (<see cref="ExpressionTypes.CommonType"/>) or the widest number
        /// among numeric results.</summary>
        private BoundType? ResultJoin(AstNode branch)
        {
            var join = Join(branch, _typed.TypeOf, _analysis);
            // A construction refused for a sibling pair joins at its agreeing
            // instance, so the refusal hides no join refusal (§3.3.1, #1473).
            var judgedOf = JoinTypeOf(ResultFlow.Leaves(branch).Concat(ResultFlow.Results(branch).Select(result => result.Node)), branch);
            var unjudged = Disagreement(branch, join, _typed.TypeOf, _analysis);
            _typed.RecordJoin(branch, join,
                judgedOf is null ? unjudged : Disagreement(branch, Join(branch, judgedOf, _analysis), judgedOf, _analysis), unjudged);
            // Held in another value, it has no type where its join is refused,
            // as in its control; a `let` over it keeps the type a later use
            // reads (§3.3.1, §3.15.3).
            if (judgedOf is not null && !_letValues.Contains(branch) && JoinRefusedAtItsInstance(branch, beside: true))
            {
                _ownJoinRefusals.Add(branch);
                return null;
            }
            return join is { Agrees: true, Unknown: false, Type: { } landing }
                ? _analysis.Relocate(landing, branch.Location)
                : HostJoin(branch);
        }

        /// <summary>The join of results that need no landing slot: the type
        /// the host gives them as they stand.</summary>
        private BoundType? HostJoin(AstNode branch) => Results(branch switch
        {
            IfExpr conditional => [conditional.ThenBranch, conditional.ElseBranch],
            MatchExpr match => match.Arms.Select(arm => arm.Body),
            TableExpr table => table.Rows.Select(row => row.Result),
            _ => [],
        }, branch);

        /// <summary>The type of each node, where <paramref name="results"/>
        /// hold a construction refused for a sibling pair: as it takes part in
        /// their join (<see cref="JoinTypes"/>). Null where none does.
        /// An empty result of a branch nested in <paramref name="nested"/> that
        /// the join of all results gives no type is read where that branch's
        /// own join lands it, as in the control.</summary>
        private Func<AstNode, BoundType?>? JoinTypeOf(IEnumerable<AstNode> results, AstNode? nested = null)
        {
            if (JoinTypes(results, _typed.TypeOf, _typed, _analysis) is not { } joined) return null;
            void Land(AstNode branch)
            {
                foreach (var inner in BranchResults(branch).Where(ResultFlow.Branches))
                {
                    if (BranchResults(inner).Any(part => Empty(part) && joined.TryGetValue(part, out var flat) && flat is null))
                    {
                        if (Audit is { } audit) audit.Joins++;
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

        /// <summary>The type <paramref name="types"/> join at, as
        /// <see cref="Results"/> joins the types of results.</summary>
        private BoundType? TypesJoin(List<BoundType> types, AstNode branch)
        {
            if (SiblingJoin(types.Select(type => (branch, type)).ToList(), _analysis) is not null)
                return null;
            if (ExpressionTypes.CommonType(types, _analysis) is { } common) return common;
            BoundType? join = null;
            foreach (var type in types)
            {
                join = join is null ? NumericJoin(type, type, branch.Location) : NumericJoin(join, type, branch.Location);
                if (join is null) return null;
            }
            return join;
        }

        /// <summary>Two numbers join at the higher rank, through options
        /// layer by layer (<c>Option&lt;Integer&gt;</c> and
        /// <c>Option&lt;Decimal&gt;</c> at <c>Option&lt;Decimal&gt;</c>). Two
        /// lists of different elements join elsewhere, where a stored list
        /// lands element by element (<see cref="ConversionLattice.StoredLands"/>).</summary>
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

        /// <summary>The union a payload construction of a variant builds:
        /// <c>E.Kind { … }</c>, or a bare <c>Kind { … }</c> the slot's union or
        /// the one visible union declares.</summary>
        private BoundType? ConstructedVariant(ConstructExpr construct, BoundType? expected)
        {
            if (construct.Type.Name.Contains('.'))
                return ExpressionTypes.VariantReferenceOf(
                    construct, _current?.Scope ?? new Dictionary<string, string>(), _analysis);
            return typer.VariantOf(construct.Type.Name, expected) is Symbol.Variant variant ? variant.Owner : null;
        }

        /// <summary>Names the owners of a payload case that import lists leave
        /// out. Suggests spellings only if each owner has one that binds.</summary>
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

        /// <summary>A verify expectation names an error member; only its payload is evaluated.</summary>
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
                    : RejectionForms.ResolveTarget(form, channel?.Type.Name, _analysis.RejectionScope);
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

        /// <summary>
        /// Whether a record check's rejection <paramref name="form"/> reads a
        /// field (<see cref="RejectionForms.FieldHeaded"/>). It is then typed
        /// as a member path, as in a transition's rejection, which the member
        /// rules judge.
        /// </summary>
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
            && (ObligationPolicy.ObligationPolicyFunctions.FunctionCheckReadsMemberValue(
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

        /// <summary>An opaque rejection identity: its kind name resolves to a
        /// kind of <c>ValidationError</c>, and its payload is typed as written.</summary>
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

        /// <summary>The entries of an opaque rejection's head: a
        /// <c>ValidationError</c> of the kind it names (language reference,
        /// §3.5). Its arguments are typed apart.</summary>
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
            // The emitter builds a declared member here, so it owes its
            // payload as on a declared channel: the payload of the owner the
            // head's qualifier and type name as one pair, never the type's
            // last segment.
            if (head == form && !typer._expectedRejections.Contains(form)
                && RejectionForms.Resolve(form) is { Owner: not null } written
                && RejectionHeads.Judge(written, ChannelSet.Empty, _analysis.RejectionScope)
                    .WrittenOwner?.PayloadOf(written.Variant) is { Count: > 0 } fields)
                PayloadHole(form, fields);
        }

        /// <summary>The merges a read of a <c>let</c> whose value is
        /// <paramref name="value"/> gives their type (§3.3.1): each list
        /// literal, <c>if</c>, <c>match</c>, <c>table</c> or open map literal
        /// that the value is or reaches through list elements, <c>Some</c>
        /// payloads, branch results and block trailing expressions.</summary>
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

        /// <summary>Whether every branch of a <c>match</c> or an <c>if</c>
        /// is a block that gives no value: the statement form.</summary>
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

        /// <summary>A branch that gives no value: a block with no trailing
        /// value, or whose trailing value is itself a statement-form branch,
        /// a bare statement-form <c>match</c> as an arm (the emitter lowers
        /// it as a statement, #1355), or a statement.</summary>
        private static bool StatementBranch(AstNode branch) =>
            (branch is ExprStatement { Expression: var inner } ? inner : branch) switch
            {
                Block { TrailingExpr: null } => true,
                Block { TrailingExpr: MatchExpr or IfExpr } block => Statements(block.TrailingExpr!),
                MatchExpr nested => Statements(nested),
                ReturnStatement or RejectStatement or EmitStatement or LetStatement or IfStatement => true,
                _ => false,
            };

        /// <summary>The function a call names, wherever it is declared, less
        /// another module's private one, whose call has no type.</summary>
        private FunctionDecl? CalledFunction(CallExpr call) =>
            _typed.SymbolOf(call.Target) is Symbol.Declaration declaration && !typer.NamesAHiddenFunction(declaration)
                ? typer.FunctionNamed(declaration.Module, declaration.Name)
                : null;

        /// <summary>Records the type of each value-headed prefix of a path:
        /// the rewrite before emission splits <c>Box.Full.Items.Head.Value</c>
        /// at the intrinsic, and the emitter spells the receiver it reads.</summary>
        private void PathPrefixes(QualifiedIdentifierExpr path, ImmutableDictionary<string, Symbol> env)
        {
            for (var count = path.Parts.Count - 1; count >= 2; count--)
            {
                var prefix = new QualifiedIdentifierExpr([.. path.Parts.Take(count)], path.Location);
                switch (typer.ResolvePath(prefix.Parts, env, _current))
                {
                    // A rejection read in the prefix is held by its declaring
                    // owner, which the emitter spells where the path spells
                    // another owner (an alias), or where the head is a value
                    // of the owner's name whose type lacks the member (a field
                    // `Acct: Account`), which the host would read instead. A
                    // value whose type declares the member is that member.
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
                    // The receiver of the members after it, which the emitter
                    // spells by its owner's declaring module.
                    case Symbol.Variant variant:
                        _typed.RecordPathPrefixCase(path.Location, count, variant);
                        break;
                }
            }
        }

        /// <summary>Whether the path's head is a value whose type declares the
        /// segment after it, which reads that member (a field
        /// <c>Acct: Inner</c> whose <c>Inner</c> has <c>Negative</c>).</summary>
        private bool HeadValueDeclares(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env)
        {
            if (parts.Count < 2 || !ValueHead(parts, env, _current))
                return false;
            var headType = (env.TryGetValue(parts[0], out var bound) ? typer.BindingType(bound) : null)
                ?? (_current is { } here && here.Types.TryGetValue(parts[0], out var declared) ? _analysis.BindType(declared) : null)
                ?? (_current is { } at
                    ? ExpressionTypes.Synthesize(new IdentifierExpr(parts[0], new SourceLocation(0, 0)),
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
                _analysis.MemberTypeOf(owner, member) ?? MemberRead(owner, member, node) ?? ExpressionTypes.AliasValue(owner, member, _analysis),
            Symbol.Capability capability when Capabilities.DeclaredType(capability.Name) is { } slot =>
                _analysis.BindType(slot),
            _ => null,
        };

        /// <summary>A bare variant (<c>Gone</c>, <c>Kept(1)</c>,
        /// <c>Kept { Count: 1 }</c>) whose union its slot names, or a
        /// <c>fold</c> whose seed is one or is a hole.</summary>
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

        /// <summary>
        /// A local whose binding the table types at a generic union's
        /// instance, where the binder scope reads the declaration's own
        /// spelling: <c>v</c> of <c>Box.Full(v)</c> over a
        /// <c>Box&lt;Integer&gt;</c> is an <c>Integer</c>, not <c>T</c>, and
        /// <c>let b = Box.Full(n)</c> is a <c>Box&lt;Integer&gt;</c> (#1241, D2).
        /// </summary>
        private BoundType? InstantiatedBinding(AstNode node)
        {
            // A recorded type whose top layer is finished, such as a map of
            // refused constructions' own types (§3.3.1), tells a read more
            // than a scoped reading that is open anywhere and differs from it.
            if (node is not IdentifierExpr
                || _typed.SymbolOf(node) is not { } local || local is not (Symbol.Let or Symbol.ArmBinder)
                || typer.BindingType(local) is not { } recorded
                || Unfinished(recorded))
                return null;
            var scoped = _current is { } site
                ? ExpressionTypes.Synthesize(node, site.Scope, site.Types, site.BoundTypes, _analysis, site.Binders)
                : null;
            return scoped is not null && UnfinishedWithin(scoped) && !ModuleAnalysis.SameType(scoped, recorded)
                ? _analysis.Relocate(recorded, node.Location)
                : null;
        }

        /// <summary>A type that still spells a type parameter, or a generic
        /// union, shape, entity or built-in container without its type
        /// arguments.</summary>
        private bool Unfinished(BoundType type) =>
            MentionsTypeParameter(type)
            || ExpressionTypes.OpenContainer(type)
            || type.TypeArguments.Count == 0
               && (_analysis.GenericUnionOf(type) is not null
                   || _analysis.ResolveBaseType(type)?.Base is { TypeArguments.Count: 0 } resolved
                      && _analysis.DeclarationOf(resolved) is { Arity: > 0, Declaration: ShapeDecl or EntityDecl });

        /// <summary>Whether any part of <paramref name="type"/> is unfinished
        /// (<c>List&lt;Pair&gt;</c> holds an open <c>Pair</c>).</summary>
        private bool UnfinishedWithin(BoundType type) => Unfinished(type) || type.TypeArguments.Any(UnfinishedWithin);

        private static bool MentionsTypeParameter(BoundType type) =>
            type.Identity is BoundTypeIdentity.TypeParameter || type.TypeArguments.Any(MentionsTypeParameter);

        /// <summary><c>Box.Empty</c> for a generic union <c>Box</c>: a
        /// variant whose type arguments are not written, so its slot pins
        /// them (#1241, D2).</summary>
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

        /// <summary>
        /// Every node a <c>map</c> callback's result flows through, as
        /// <see cref="ResultFlow.Results"/> reads it: each branch and its
        /// leaves, a <c>Some</c> and its payload, a list builder and its items,
        /// and a nested <c>map</c> with its callback's result. The emitter writes
        /// them all as they are when it converts the list the call returns.
        /// </summary>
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

        /// <summary>A literal, a negated one, or an option of one: a value
        /// whose spelling its slot reads.</summary>
        private static bool LiteralShaped(AstNode node) => node switch
        {
            LiteralExpr => true,
            UnaryExpr { Operator: "-", Operand: LiteralExpr } => true,
            SomeExpr some => LiteralShaped(some.Value),
            // A list of constants: `[Some(4), None]` beside a declared list.
            ListExpr list => list.Elements.Count > 0 && list.Elements.All(item => LiteralShaped(item) || HoleShaped(item)),
            _ => false,
        };

        /// <summary>A value whose type only a slot can give: <c>None</c>,
        /// <c>[]</c>, and a <c>Some</c>, list or branch built of them.</summary>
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

        /// <summary>The type <paramref name="parts"/> join at. Where they hold
        /// a construction refused for a sibling pair, each part is one result
        /// at the type it takes part in the join with
        /// (<paramref name="judged"/>, <see cref="JoinTypeOf"/>), also a
        /// branch or a <c>Some</c> of one.</summary>
        private BoundType? JoinedParts(IReadOnlyList<AstNode> parts, AstNode at, Func<AstNode, BoundType?>? judged) =>
            judged is null ? Results(parts, at)
            : parts.Select(judged).ToList() is var types && types.All(type => type is not null)
                ? TypesJoin([.. types.OfType<BoundType>()], at)
                : null;

        /// <summary>
        /// Binds the type parameters <paramref name="pattern"/> mentions to
        /// the parts of <paramref name="actual"/>, the type of the argument
        /// <paramref name="at"/>, and judges each part against the distinct
        /// evidence its parameter already has (§3.3.1, #1473): against the
        /// first earlier type it holds a sibling of, it is TRULIC2093 at
        /// <paramref name="at"/> for each sibling pair, and a slot refusal of
        /// such a pair at <paramref name="at"/> stands aside for it.
        /// Returns false when a pair is refused.
        /// </summary>
        private bool BindEvidence(BoundType pattern, BoundType actual, string module, string declaration,
            Dictionary<string, List<BoundType>> bindings, AstNode at)
        {
            var agrees = true;
            // The pairs found between two evidence types of these bindings: an
            // argument that repeats one of the types is refused for the same
            // pairs, with no comparison of its own (#1473).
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

        /// <summary>Takes back the slot refusal at <paramref name="at"/> when it
        /// refuses one of <paramref name="pairs"/>, in either order: the
        /// evidence's TRULIC2093 is that pair's one diagnostic. A refusal under
        /// <paramref name="at"/> stays, as a child refusal that blocks it.</summary>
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

        /// <summary>The instance of <paramref name="owner"/> whose evidence
        /// agrees: a type parameter whose distinct evidence holds no sibling
        /// pair is its first evidence, and any other stays the parameter, so a
        /// field that mentions it has no slot. A construction refused for a
        /// pair walks its other fields at it, so the refusal hides no other.</summary>
        private BoundType AgreeingInstance(BoundType owner, string module, string declaration, IReadOnlyList<string> parameters,
            Dictionary<string, List<BoundType>> bindings) =>
            owner with
            {
                TypeArguments = [.. parameters.Select(parameter =>
                    bindings.TryGetValue(parameter, out var evidence) && !MentionsAParameter(evidence[0])
                    && ConversionLattice.SiblingsAmong(evidence, _analysis) is null
                        ? evidence[0]
                        : new BoundType(TypeRef.Simple(parameter), new BoundTypeIdentity.TypeParameter(module, declaration, parameter), []))],
            };

        /// <summary>The instance <paramref name="agreeing"/> has where each
        /// parameter with a sibling pair is its first evidence, as in the
        /// program with the later sibling replaced by the earlier.</summary>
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

        /// <summary>Takes back the holes raised since <paramref name="start"/>
        /// at or under <paramref name="values"/>, which are walked again at
        /// their slots.</summary>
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

        /// <summary>
        /// Repeated generic evidence at an inherited slot (§3.3.1): a generic
        /// construction or variant there took its instance from a reader's
        /// pin, which is no target, so its fields' own types are read as
        /// evidence, as with no slot. A sibling pair among them is TRULIC2093
        /// at the later field, and the field's slot refusal is withdrawn, so
        /// the pair has one diagnostic. Evidence that agrees, or that cannot
        /// decide a parameter (<c>[]</c>), keeps the pin's instance (#1241).
        /// </summary>
        private bool RefuseInheritedEvidence(AstNode node)
        {
            if (GenericFields(node) is not (var module, var declaration, _, _, _, var fields))
                return false;
            var bindings = new Dictionary<string, List<BoundType>>(StringComparer.Ordinal);
            // A field's slot refusal stands aside while the evidence is judged:
            // a node holds one hole, so the pair's TRULIC2093 would otherwise be
            // dropped beside it. It comes back when the evidence agrees, or when
            // the field's parameters hold no sibling pair (#1473). A slot the
            // reader alone gives refuses no field of a refused construction,
            // so a refusal there keeps it aside.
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

        /// <summary>The fields of a generic shape construction or brace variant
        /// that spells no type arguments, each with its declared type, and the
        /// declaration they belong to.</summary>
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

        /// <summary>Records the slot a peer gives each part of
        /// <paramref name="node"/> (<see cref="_peerSlot"/>): derived from
        /// <paramref name="given"/>, the slot a peer gives the node itself, or
        /// else from the own types of the node's other parts.</summary>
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
                            ?? new BoundType(TypeRef.Simple(parameter), new BoundTypeIdentity.TypeParameter(module, declaration, parameter), []))],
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

        /// <summary>The type <paramref name="part"/> had in the round that typed
        /// its <c>let</c> with no slot (<see cref="KeepUnpinnedTypes"/>), so no
        /// pin order or round count changes it.</summary>
        private BoundType? OwnType(AstNode part) =>
            typer._unpinnedTypes.TryGetValue(part, out var type) ? type : null;

        /// <summary>After the round with no pins, keeps the type of every part
        /// of each <c>let</c> value that a later read may pin, where a
        /// construction was refused for a sibling pair.</summary>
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

        /// <summary>Whether a pinned value holds a generic construction that an
        /// earlier round refused for a sibling pair: only then does a peer's
        /// slot need choosing (<see cref="_peerSlot"/>).</summary>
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
                                + $"`{transition.Owner?.Type.Format() ?? "its block"}`; the block declares "
                                + (transition.Entries.Count == 0
                                    ? "none"
                                    : string.Join(", ", transition.Entries.Select(name => $"`{name}`"))));
                    }
                    else
                        Callee(call, env, expected);
                    if (_typed.SymbolOf(call.Target) is Symbol.Declaration called)
                        _typed.RecordSymbol(call, called);
                    var slots = CallSlots(call, expected);
                    // A positional generic variant the inherited walk reached: its
                    // symbol is known only now, so its arguments at a type
                    // parameter take their missing written slot from here (§3.3.1).
                    if (_inherited.Contains(call) && GenericVariant(call) is { } inheritedVariant
                        && GenericPayloadOf(inheritedVariant) is { } inheritedPayload)
                        for (var i = 0; i < call.Arguments.Count && i < inheritedPayload.Count; i++)
                            if (_analysis.BindType(inheritedPayload[i].Type) is { } declaredPayload && MentionsTypeParameter(declaredPayload))
                                Inherit(call.Arguments[i]);
                    // An added item's target is a declared receiver, or a type
                    // written at the call that the receiver's type equals; any
                    // other receiver is typed by its own items (§3.3.1).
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
                        // The receiver's element comes from the refused value, so
                        // an item takes no instance from it; the pair keeps its one
                        // diagnostic at the receiver (§3.3.1).
                        if (CalledMember(call.Target) is "add" or "set")
                            foreach (var item in call.Arguments) _followers.Add(item);
                    }
                    // A callback over a value that has no type has none either where
                    // its parameter is open (see Lambda).
                    if (call.Target is MemberAccessExpr { Object: var untyped } && _untyped.Contains(untyped))
                        foreach (var lambda in call.Arguments.OfType<LambdaExpr>())
                            for (AstNode at = lambda; at is LambdaExpr follower; at = follower.Body)
                                _untyped.Add(follower);
                    if (intrinsic is { Receiver: { } receiver })
                        _typed.RecordReceiver(call, receiver);
                    var seedIndex = intrinsic is { Name: "fold" } && call.Arguments.Count == 2 ? 0 : -1;
                    for (var i = 0; i < call.Arguments.Count; i++)
                    {
                        // A seed refused for its sibling evidence leaves the
                        // accumulator unknown; the pair has its one diagnostic.
                        if (i == seedIndex + 1 && seedIndex >= 0 && call.Arguments[i] is LambdaExpr seeded
                            && _typed.TypeOf(call.Arguments[seedIndex]) is null
                            && _typed.HasSiblingRefusalBelow(call.Arguments[seedIndex], _analysis))
                        {
                            _followers.Add(seeded);
                            if (seeded.Body is LambdaExpr inner) _followers.Add(inner);
                        }
                        if (i == seedIndex + 1 && seedIndex >= 0 && call.Arguments[i] is LambdaExpr step
                            && FoldAccumulator(call, call.Arguments[seedIndex], expected, intrinsic?.Receiver) is { } accumulator)
                        {
                            _lambdaHints[step] = accumulator;
                            _foldAccumulators[call] = accumulator;
                            // The step's result is a slot of the accumulator
                            // (#1241, AC4): the body of `acc => x => body` is
                            // checked there, so the table records where each
                            // result lands.
                            if (step.Body is LambdaExpr next && !_lambdaResults.ContainsKey(next))
                            {
                                _lambdaResults[next] = accumulator;
                                typer.Source(next.Body, "the seed of 'fold'");
                                // An accumulator the seed infers is no target for
                                // the step's result (§3.3.1); a written one is.
                                if (expected is null || _inherited.Contains(call)) Inherit(next.Body);
                            }
                        }
                        // A `map` callback's result is an element of the slot.
                        if (intrinsic is { Name: var mapped } && call.Arguments[i] is LambdaExpr mapper
                            && IntrinsicCallSignatures.CollectionOperation(mapped) is { ResultKind: CollectionResultKind.LambdaList }
                            && Argument(expected, "List", 0, 1) is { } produced)
                        {
                            _lambdaResults[mapper] = produced;
                            _mappedLists[call] = _analysis.BuiltInType("List", [produced], call.Location);
                        }
                        // An element callback's parameter is an element of
                        // the receiver the table types.
                        if (intrinsic is { Name: var walked, Receiver: { } walkedReceiver }
                            && call.Arguments[i] is LambdaExpr walker && !_lambdaHints.ContainsKey(walker)
                            && IntrinsicCallSignatures.CollectionOperation(walked) is
                                { CallbackKind: CollectionCallbackKind.Element, CallbackArgumentIndex: var callbackAt } walkContract
                            && callbackAt == i
                            && IntrinsicCallSignatures.ResolveCollectionReceiver(walkContract, walkedReceiver, _analysis)?.Element is { } walkedElement)
                            _lambdaHints[walker] = walkedElement;
                        // `reduce`'s accumulator is an element of the receiver.
                        if (intrinsic is { Name: "reduce" } reduce
                            && call.Arguments is [LambdaExpr combine]
                            && ReducedElement(reduce.Receiver, combine) is { } element)
                            _lambdaHints[combine] = element;
                        var slot = slots is not null && i < slots.Count ? slots[i] : null;
                        if (i == seedIndex && slot is null)
                        {
                            slot = FoldAccumulator(call, call.Arguments[seedIndex], expected, intrinsic?.Receiver)
                                ?? expected ?? _analysis.FoldSlotOf(call);
                            // A seed the slot neither builds nor is given
                            // (`ms.fold(m, …)`, `ms.fold(Some(m), …)`) is the
                            // accumulator, which the emitter lowers as the
                            // seed is: it takes the slot with every alias read
                            // through, so a literal in it keeps the slot's
                            // number and no part of it lands at an alias.
                            if (slot is not null && !SlotBuiltSeed(call.Arguments[i]) && _analysis.FoldSlotOf(call) is null)
                                slot = ExpressionTypes.UnaliasedType(slot, _analysis);
                        }
                        // The emitter lowers such a seed at its own type
                        // (`ExpressionEmitter.IsFoldSeededAtItsSlot`).
                        if (i == seedIndex && !NumericNarrowingAnalyzer.SeedTakesTheSlot(call.Arguments[i]))
                            _typed.RecordOwnTypeSeed(call.Arguments[i]);
                        // A callback's parameter is declared only when its source
                        // is: the receiver for an element, the seed (or a written
                        // result) for a fold's accumulator (§3.3.1).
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
                    // The operator rules own their operands' fit (TRULIC2116,
                    // TRULIC2117): an operand typed by the other is no slot.
                    typer._rowSlots.Add(binary.Left);
                    typer._rowSlots.Add(binary.Right);
                    typer._wantsPayload.Add(binary.Left);
                    typer._wantsPayload.Add(binary.Right);
                    _typed.RecordOperand(binary.Left);
                    _typed.RecordOperand(binary.Right);
                    if (binary.Operator is "&&" or "||" or "and" or "or")
                    {
                        var operand = $"an operand of `{binary.Operator}`";
                        Value(binary.Left, env, Condition(binary.Left, operand));
                        Value(binary.Right, env, Condition(binary.Right, operand));
                        return;
                    }
                    // Two lists of constants compare at their joined type
                    // (§3.7.5), so `[] == [None]` is a List<Option<Integer>>.
                    if (binary.Operator is "==" or "!=" && (HoleShaped(binary.Left) || HoleShaped(binary.Right))
                        && ConstantListJoin.Join(binary.Left, binary.Right, ConstantType, _analysis) is { } joined)
                    {
                        Value(binary.Left, env, joined);
                        Value(binary.Right, env, joined);
                        return;
                    }
                    // An operand whose type is a hole (`None`, `[]`) takes
                    // the other operand's type, as at any slot; so does a bare
                    // variant compared with a value, and a fold over either,
                    // and a literal (`Some("2026-01-01")` beside an
                    // `Option<Date>`) compared or ordered with a value.
                    var equality = binary.Operator is "==" or "!=";
                    var comparison = equality || binary.Operator is "<" or "<=" or ">" or ">=";
                    // A guarded read compared or ordered with an `Option` stays
                    // one; beside a value of another type it is its payload
                    // (#1360).
                    if (comparison)
                        KeepsOptionBeside(binary.Left, binary.Right);
                    bool Takes(AstNode operand) => HoleShaped(operand)
                        || equality && TakesItsSlot(operand, env)
                        || comparison && LiteralShaped(operand) && ExpressionTypes.AsNumericLiteral(operand) is null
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
                        // Two constants each keep their own type: `[[1]] == [[1.5]]`
                        // is refused by the equality rule, not retyped.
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
                    // Beside constructions refused for a sibling pair whose
                    // join the control refuses, the others land at no type,
                    // not at one read from the refused syntax (§3.3.1).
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

        /// <summary>
        /// The slot an empty <c>[]</c> receiver takes from a member whose
        /// named signature states a <c>List&lt;String&gt;</c> receiver
        /// (<c>[].join("|")</c>), or null. A literal with elements is typed by
        /// them, so a wrong element stays the signature's TRULIC2120.
        /// </summary>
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
                    _typed.RecordSymbol(target, new Symbol.Declaration(typer._module.Name, rowOwner.Name));
                    return;
                case IdentifierExpr or QualifiedIdentifierExpr:
                {
                    var outer = _current;
                    _current = sites.Find(target) ?? _current;
                    if (typer.ResolveCallee(target, env, _current, expected) is { } symbol)
                    {
                        _typed.RecordSymbol(target, symbol);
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
                    // A member that returns its receiver's own type gives
                    // the receiver the call's slot where the emitter writes
                    // it there: a map, or a list builder an `add` extends
                    // (ListBuilders), not a stored or computed list. A
                    // guarded `Option` receiver of an intrinsic is its
                    // payload (#1360); a function that takes a receiver
                    // types it at its own parameter.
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
                    // Typed alone, the receiver was refused for a sibling pair the
                    // slot may type, or it has a type that fills the parameter
                    // (or one still open): type it again at the parameter.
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

        /// <summary>
        /// A row of a generic union's block (#744, C5). The arguments at a
        /// slot typed by the union's parameters are typed first, on their own,
        /// and pin them (<c>1</c> at <c>v: T</c> is <c>T = Integer</c>); the
        /// state is then read at that instantiation, or pins it itself
        /// (<c>Full(3)</c>). The expectation is read at the same instance. A
        /// row nothing pins is TRULIC2145 at the row, since no instantiation
        /// can be named for the host to run.
        /// </summary>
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
                // After the pin an argument is walked at its instantiated slot,
                // and the type it has there is evidence too (#1473), unless
                // the slot types it part by part.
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
                    // Read on its own, the state either pins what is left or
                    // leaves the row unpinned, which the row reports below.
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
            // Nothing pins the instantiation: the row is refused here, and a
            // variant of its expectation that only the row could pin says
            // nothing more.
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
            // A subject application pairs its arguments as the row's inputs
            // do: the parameters, then the capabilities in `using` order.
            if (call.Target is ItExpr && rowOwner is not null)
            {
                var subjectSlots = call.Arguments.Select((_, i) => PositionalRowSlot(rowOwner, i)).ToList();
                Sources(call, i => subjectSlots[i] is var (_, name, kind)
                    ? Binding.RowSlot.SourceIn(kind, name, $"function '{rowOwner.Name}'")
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
            // A type case is written over the one value it holds, a value of
            // the case's type: `Payment.Card(card)` (#1241, D8).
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
                // A generic union's payload is read at its instance; a field
                // whose type parameter nothing pins yet is no slot.
                var slots = payload.Select(field => _analysis.BindType(field.Type) is { } bound
                        && _analysis.Instantiated(bound, owner) is var instantiated
                        && !MentionsTypeParameter(instantiated)
                    ? instantiated
                    : null).ToList();
                if (owner.TypeArguments.Count > 0)
                    for (var i = 0; i < call.Arguments.Count && i < slots.Count; i++)
                        if (slots[i] is not null)
                            _payloadSlots[call.Arguments[i]] = $"payload field '{payload[i].Name}' of variant '{owner.Type.Name}.{variant}'";
                Sources(call, i => $"payload {i + 1} of {CalleeSpelled(call.Target, "variant")}");
                return slots;
            }
            // A function's parameters, read in the module that declares it:
            // the name resolved to it, whatever local union shares the
            // spelling.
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
            return parameters?.Select(p => p is null ? null : _analysis.BindType(p.Type)).ToList();
        }

        /// <summary>Records what declares each argument's slot.</summary>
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
                    // Each segment reads a field of the record before it, and
                    // an index reads the element of a list or the value of a
                    // map entry: the slot the emitter rebuilds.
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
                        typer.Source(indexed.Value, $"field '{string.Join(".", indexed.Segments.Select(s => s.Index is null ? s.FieldName : s.FieldName + "[…]"))}' of '{owner.Type.Name}'");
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
            // A bare case of the slot's union, `Checking { Rid: rid, Nights: n }`
            // (#744, local recheck R2), fills its payload fields as the call
            // form fills its arguments.
            var fields = _analysis.ConstructFields(construct.Type)
                ?? (!construct.Type.Name.Contains('.') && construct.Type.TypeArgs.Count == 0
                    && typer.VariantOf(construct.Type.Name, type) is Symbol.Variant { Owner: var owner, Name: var variant }
                    && owner.TypeArguments.Count == 0
                        ? _analysis.VariantDomainOf(owner, typer.InjectionScope)?.PayloadOf(variant)
                        : null)
                // A qualified case, `E.Bad { Place: … }`, fills the payload
                // fields of the union or error it builds.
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
                if (slot is null && name is not null && fields?.FirstOrDefault(f => f.Name == name) is { } declared)
                    slot = _analysis.BindType(declared.Type);
                // In a shape's, an entity's or a case's construction a path's
                // value has the field at its end as context only, as in an
                // example (BuildSlot): the path is refused (TRULIC2010).
                if (assignment.Path.Count > 1 && (builds ? record : PayloadCase(construct, type)) is { } holder)
                {
                    typer._pathValues.Add(assignment.Value);
                    slot = typer.PathSlot(holder, assignment.Path);
                    typer.Source(assignment.Value, FieldSource(holder, assignment.Path));
                }
                else if (name is not null && type is not null)
                    typer.Source(assignment.Value, $"field '{name}' of '{type.Type.Name}'");
                Value(assignment.Value, env, slot);
            }
        }

        /// <summary>The case type of the variant a payload construction of
        /// <paramref name="owner"/> builds, whose fields are its payload read
        /// where the union is declared; null for any other construction.</summary>
        private BoundType? PayloadCase(ConstructExpr construct, BoundType? owner) =>
            owner is not null
            && _analysis.CaseTypeOf(owner, construct.Type.Name.Split('.')[^1], typer.InjectionScope)
                is { Identity: BoundTypeIdentity.Case } @case
                ? @case
                : null;

        /// <summary>The member a call names on a receiver, spelled
        /// <c>x.fold</c> or, over a path, <c>Holder.Sample.Value.fold</c>.</summary>
        private (string Name, BoundType? Receiver)? IntrinsicMember(AstNode target) => target switch
        {
            MemberAccessExpr member => (member.MemberName, _typed.TypeOf(member.Object)),
            QualifiedIdentifierExpr { Parts.Count: > 1 } path when _typed.SymbolOf(path) is Symbol.Member { Owner: var owner } =>
                (path.Parts[^1], owner),
            QualifiedIdentifierExpr { Parts.Count: > 2 } path when _typed.SymbolOf(path) is Symbol.BuiltIn =>
                (path.Parts[^1], ExpressionTypes.Synthesize(
                    new QualifiedIdentifierExpr([.. path.Parts.Take(path.Parts.Count - 1)], path.Location),
                    new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis)),
            _ => null,
        };

        /// <summary>The argument slots of an intrinsic on a byte string, a list
        /// or a map: a count, or the element, key or value type of the
        /// receiver.</summary>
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
                && _analysis.ResolveBaseType(receiver)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments: [var element] })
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
            // Over a call that can reject (§4.2), an arm names a kind of the
            // callee's error union or matches the success value.
            var form = RejectionSites.HandlingOf(match, _analysis.HandlingForms);
            var errors = form is not null
                ? _analysis.BindTypeIn(form.Errors, form.ErrorsModule)
                : null;
            // At the handling form the call is not unwrapped: the subject is
            // its Result, whose arms are the success value and each kind. A
            // tree the rewrite has not marked reads a match over a call that
            // has a handling form as that Result; any other call is its
            // success value.
            if (form is not null && subject is not null && errors is not null)
                _typed.RecordType(match.Subject, _analysis.BuiltInType("Result", [subject, errors], match.Subject.Location));
            else if (form is null && typer.Unmarked && subject is not null
                     && match.Subject is CallExpr or ItExpr
                     && _typed.SymbolOf(match.Subject is CallExpr subjectCall ? subjectCall.Target : match.Subject)
                         is Symbol.Declaration declaration
                     && typer.FunctionNamed(declaration.Module, declaration.Name) is { } callee
                     && ExternContracts.ReturnsResult(callee)
                     && _analysis.DomainsOfModule(declaration.Module) is { } calleeScope
                     && RejectionSites.HandlingFormOf(
                         callee, _analysis.CallEmits(match.Subject is CallExpr { Target: not ItExpr } called
                             ? called.Target : new IdentifierExpr(callee.Name, match.Subject.Location)), calleeScope, out _) is { } unmarked
                     && _analysis.BindTypeIn(unmarked.Errors, unmarked.ErrorsModule) is { } calleeErrors)
                _typed.RecordType(match.Subject, _analysis.BuiltInType("Result", [subject, calleeErrors], match.Subject.Location));
            var holeSlot = expected;
            var untyped = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var typedBodies = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var contexts = new List<(MatchArm Arm, HashSet<AstNode> Binders,
                ImmutableDictionary<string, Symbol> Env, BoundSite? Site, BoundType? Subject, int Start, int End)>();
            foreach (var arm in match.Arms.OrderBy(arm => HoleShaped(arm.Body)))
            {
                var binders = new HashSet<AstNode>(
                    ExpressionTypes.ArmBindingIdentifiers(arm.Pattern, form), ByReference.Instance);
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
                _kindArmOf = KindArm(form, arm);
                Pattern(arm.Pattern, armSubject, binders, bodySite);
                _kindArmOf = null;
                contexts.Add((arm, binders, armEnv, bodySite, armSubject, start, _holes.Count));
            }
            var live = new HashSet<AstNode>(
                MatchArmSubsumption.LiveArmsDuringTyping(
                    match, subject is not null && IsBuiltIn(subject, "Boolean"), _typed)
                    .Select(entry => (AstNode)entry.Arm),
                ByReference.Instance);
            for (var i = contexts.Count - 1; i >= 0; i--)
            {
                var context = contexts[i];
                if (live.Contains(context.Arm)) continue;
                Retract(context.Start, context.End);
                _deadArm = true;
                _patternEnv = env;
                _kindArmOf = KindArm(form, context.Arm);
                Pattern(context.Arm.Pattern, context.Subject, context.Binders, context.Site);
                _kindArmOf = null;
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

        /// <summary>
        /// Walks again, at the join of a branch no slot types, each result
        /// that holds a map literal of another type (review B2): a map
        /// literal's own type is the join of its entries, so
        /// <c>Map { "a": 1 }</c> beside <c>Map { "a": 1.5 }</c> is typed again
        /// as the <c>Map&lt;String, Decimal&gt;</c> they join at, as a list
        /// literal lands its items there. The results come in the order they
        /// were walked, each with the holes it raised.
        /// </summary>
        private void MapsAtJoin(
            List<(AstNode Result, ImmutableDictionary<string, Symbol> Env, int Start, int End)> results,
            AstNode branch, BoundType? expected)
        {
            // Beside a construction refused for a sibling pair no result gives
            // another a slot (§3.3.1).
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

        /// <summary>
        /// Walks again, at the join of all results, each result that took no
        /// type alone: a nested branch whose own results join only beside
        /// the others (<c>if (p) { t } else { if (q) { card } else { bill } }</c>).
        /// </summary>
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

        /// <summary>Walks the hole-shaped result <paramref name="result"/> of
        /// <paramref name="branch"/>, which no slot types, at
        /// <paramref name="known"/>, its peers' type. Where they have none
        /// but their join lands it (<see cref="LandsAtJoin"/>), it is a
        /// cascade with no message instead.</summary>
        private BoundType? EmptyResult(AstNode result, AstNode branch, ImmutableDictionary<string, Symbol> env, BoundType? known)
        {
            // Unread, the peers give it no type that refused syntax gives
            // them, nor one their join refuses (§3.3.1).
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

        /// <summary>Whether the join of a merge with no slot
        /// (<paramref name="judged"/>) lands the hole-shaped
        /// <paramref name="part"/> (a <c>[]</c> or <c>None</c>) at a type:
        /// beside a construction refused for a sibling pair whose other
        /// results agree, it takes their type as in the control. The walk
        /// gives it no type of its own, so it is a cascade with no message,
        /// and the merge keeps its type (§3.3.1, #1473).</summary>
        private static bool LandsAtJoin(Func<AstNode, BoundType?>? judged, AstNode part) =>
            judged is not null && ResultFlow.Leaves(part).All(leaf => judged(leaf) is not null);

        private void Table(TableExpr table, ImmutableDictionary<string, Symbol> env, BoundType? expected)
        {
            var outerDead = _deadArm;
            var columns = table.InputVars.Select(input => Value(input, env, null)).ToList();
            var holeSlot = expected;
            var untyped = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            var typedResults = new List<(AstNode, ImmutableDictionary<string, Symbol>, int, int)>();
            // Every row's cells first, so the live rows can be asked of the
            // recorded meanings; a row the emitter drops is then typed again
            // as dead, as a dead match arm is, and its cells check nothing.
            var rows = new Dictionary<TableRow, (HashSet<AstNode> Binders, ImmutableDictionary<string, Symbol> Env, BoundSite? Site, int Start, int End)>(ByReference.Instance);
            foreach (var row in table.Rows)
            {
                var binders = new HashSet<AstNode>(ByReference.Instance);
                foreach (var pattern in row.Patterns)
                    foreach (var binder in ExpressionTypes.ArmBindingIdentifiers(pattern))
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

        /// <summary>A fact's head or an arrow's source (#744, #1241 D16),
        /// typed as a <c>match</c> arm's pattern over
        /// <paramref name="subject"/>.</summary>
        public void TransitionPattern(AstNode pattern, BoundType? subject)
        {
            var binders = new HashSet<AstNode>(ExpressionTypes.ArmBindingIdentifiers(pattern), ByReference.Instance);
            _patternEnv = ImmutableDictionary.Create<string, Symbol>(StringComparer.Ordinal);
            Pattern(pattern, subject, binders, null);
        }

        /// <summary>Whether the arm being typed is one the emitter drops
        /// (<see cref="MatchArmSubsumption.LiveArms(MatchExpr, bool, ModuleAnalysis)"/>): a
        /// pattern there that cannot match has no host error to replace.</summary>
        private bool _deadArm;

        /// <summary>The handling form whose kind arm is being typed, or
        /// null.</summary>
        private RejectionHandling? _kindArmOf;

        private RejectionHandling? KindArm(RejectionHandling? form, MatchArm arm) =>
            form is not null && arm.Pattern is not IdentifierExpr { Name: "_" } && !RejectionSites.IsValueArm(form, arm.Pattern, _analysis)
                ? form
                : null;

        /// <summary>
        /// A kind arm the rewriter re-rooted on the owner the handling form
        /// names (<see cref="RejectionSites.RerootedKind"/>), read where the
        /// owner is declared, so an import that leaves the owner out does not
        /// lose it. A declared error's member is a variant of the error; an
        /// alias's or a record's own rejection is a member, as where its owner
        /// is visible.
        /// </summary>
        private Symbol? RerootedKind(AstNode pattern)
        {
            if (_kindArmOf is null || _analysis.RerootedKind(_kindArmOf, pattern) is not { } named)
                return null;
            if (named.Owner.IsAliasRejection)
                return new Symbol.Member(null, named.Kind);
            return _analysis.BindTypeIn(TypeRef.Simple(named.Owner.Name), named.Owner.DeclaringModule) is { } owner
                ? new Symbol.Variant(owner, named.Kind)
                : null;
        }

        /// <summary>The name a binding pattern writes for its case
        /// (<c>b</c> in <c>Box b(i)</c>), with the call it names, while its
        /// case is typed: a case nested in its payload has a name of its
        /// own.</summary>
        private (CallExpr Call, IdentifierExpr Name)? _caseName;

        /// <summary>
        /// The type case a record head written with type arguments names: bare
        /// (<c>Pair&lt;Integer&gt; { … }</c>), or through the subject's union
        /// or an alias along its chain, under a module qualifier or not
        /// (<c>Hold.Pair&lt;Integer&gt; { … }</c>,
        /// <c>Lib.Hold.Pair&lt;Integer&gt; { … }</c>), as the slot variant reads
        /// <c>Hold.Box</c>.
        /// </summary>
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

            // The qualifier names a step of the subject's chain: by its own
            // name, or as the pattern-qualifier owner binds it, in the module
            // its prefix names (`Lib.Hold`), as for `Lib.Hold.Box { … }`.
            bool NamesUnion(BoundType step, string[] qualifier) =>
                qualifier.Length == 1 && string.Equals(step.Type.Name, qualifier[0], StringComparison.Ordinal)
                || _analysis.BindPatternQualifier(new ConstructExpr(written, [], written.Location)) is { } named
                   && ModuleAnalysis.SameType(named, step);
        }

        /// <summary>
        /// The case of the subject's union that a type case written with its
        /// type arguments names, and the type it holds (#1241, D8b). A generic
        /// union's case is spelled at the subject's own instantiation:
        /// <c>List&lt;Integer&gt;</c> over a <c>Loaded&lt;Integer&gt;</c> is its
        /// case <c>List&lt;T&gt;</c>, and <c>List&lt;String&gt;</c> there is no
        /// case.
        /// </summary>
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
                        var guardOperator = ExpressionTypes.Orders(subject!, _analysis)
                            ? comparison.Operator
                            : "==";
                        Hole(comparison, $"a comparison pattern orders numbers, and the subject is `{subject!.Type.Format()}`: "
                            + $"use a guard (`_ when … {guardOperator} …`) or a wildcard (`_`)",
                            DiagnosticCodes.LiteralPatternTypeMismatch);
                    }
                    return;
                case BinaryExpr or UnaryExpr:
                    Operand(pattern, subject);
                    return;
                case IdentifierExpr { Name: "_" }:
                    return;
                // A case that binds (`Gone a`, `Some s`), or a name at the top
                // of an arm, the wildcard case (#1241, D16): the name holds
                // the value the case matches.
                case BindingPattern binding:
                {
                    // `Box b(i)`: the refusal of the positional payload names
                    // the name written for the case, and no case nested in it.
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
                    if ((typer.ResolvePattern(pattern, subject) ?? RerootedKind(pattern)) is { } symbol)
                    {
                        _typed.RecordSymbol(pattern, symbol);
                        _typed.RecordType(pattern, symbol is Symbol.Variant variant ? variant.Owner : subject);
                    }
                    // An enum member through a holder has its own refusal
                    // (UndefinedReferenceAnalyzer, TRULIC2002).
                    // A case of a union this module does not import is
                    // refused at its head, naming the module (#1365).
                    else if (pattern is QualifiedIdentifierExpr unimported
                             && ImportSuggestions.UnimportedPatternHead(unimported, subjectKnown: subject is not null,
                                 namesAValue: binders.Any(b => b is IdentifierExpr { } id && id.Name == unimported.Parts[0])
                                     || _current?.Types.ContainsKey(unimported.Parts[0]) == true,
                                 _analysis) is { } refusal)
                        Hole(pattern, refusal, DiagnosticCodes.UndefinedSymbol);
                    else if (pattern is not QualifiedIdentifierExpr holder
                             || _analysis.EnumReadThroughAHolder(holder.Parts, subject) is null)
                        Hole(pattern, $"`{TrulicExpressionFormatter.Format(pattern)}` names nothing here");
                    return;
                case LiteralExpr literal:
                {
                    var literalType = LiteralType(literal, subject);
                    _typed.RecordType(literal, literalType);
                    if (literalType is null)
                        Hole(literal, $"the type of `{TrulicExpressionFormatter.Format(literal)}` cannot be inferred here");
                    else if (!_deadArm && ScalarMisfit(literalType, subject, literal))
                        Hole(literal, $"the pattern `{TrulicExpressionFormatter.Format(literal)}` is `{literalType.Type.Format()}`, "
                            + $"and the position it matches is `{subject!.Type.Format()}`, so it can never match",
                            DiagnosticCodes.LiteralPatternTypeMismatch);
                    else if (!_deadArm && NoLiteralSpells(subject) is { } remedy)
                        Hole(literal, $"the pattern `{TrulicExpressionFormatter.Format(literal)}` is `{literalType.Type.Format()}`, "
                            + $"and the position it matches is `{subject!.Type.Format()}`, "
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
                // The subject keyword applies the function under test (§6.1.2),
                // bare or with arguments: a call, so no constant to compare with.
                case ItExpr or CallExpr { Target: ItExpr }:
                    NotAConstant(pattern);
                    return;
                case CallExpr { Target: IdentifierExpr callee } called
                    when _analysis.FunctionsByName.ContainsKey(callee.Name)
                         && typer.ResolvePattern(callee, subject) is Symbol.Declaration
                         || typer.ResolvePattern(callee, subject) is Symbol.BuiltIn { Name: not "Some" } builtIn
                         && SymbolTable.IsBuiltInTypeName(builtIn.Name, includeErrorTypes: false):
                {
                    // The call is the one cause: what its arguments cannot
                    // fit follows from it.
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
                    // `Pair<Integer> p(i)`: the head is a type case written
                    // with its type arguments.
                    var head = call.Target is TypeCasePattern generic
                        ? TypeCaseHead(generic.Type, subject)?.Case
                        : typer.ResolvePattern(call.Target, subject);
                    if (head is not null) _typed.RecordSymbol(call.Target, head);
                    else Hole(call.Target, typer.UnboundHeadArgument(call.Target) ? null
                        : $"`{TrulicExpressionFormatter.Format(call.Target)}` names nothing here");
                    // A type case holds a value of its type, which no
                    // positional pattern destructures (§3.5.3). One name is
                    // read as the `Box b` the refusal names, so the arm is
                    // checked as that; anything else written inside follows
                    // from the head. The head is its own cause: an error the
                    // arm's body takes from that reading does not hide it.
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
                        // A rule of the pattern's form, not a misfit of its
                        // position: an arm the emitter drops is refused too.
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
                        // The variant the head names declares its payload, so
                        // a binder in it reads that field's type.
                        if (field is not null && call.Arguments[i] is IdentifierExpr binder && binders.Contains(binder))
                        {
                            _typed.RecordPatternSlot(binder, field);
                            _typed.RecordSymbol(binder, new Symbol.ArmBinder(binder.Name, binder));
                            _typed.RecordType(binder, field);
                        }
                        else Pattern(call.Arguments[i], field, binders, bodySite);
                    }
                    // A head that names nothing is the one cause: what its
                    // arguments cannot type follows from it, so their holes
                    // stay, silent, and a name they bind is a binder of a
                    // refused pattern.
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
                    // A variant of the subject's union is that variant,
                    // whatever shape shares its name. A type case written
                    // with its type arguments (`Pair<Integer> { V: 4 }`) is
                    // the case at the subject's instantiation.
                    var genericCase = construct.Type.TypeArgs.Count > 0
                        ? GenericTypeCaseHead(construct.Type, subject)?.Case
                        : null;
                    var asVariant = genericCase is not null
                        || construct.Type.TypeArgs.Count > 0 && !construct.Type.Name.Contains('.')
                        ? genericCase
                        : typer.ResolvePattern(
                            construct.Type.Name.Contains('.')
                                ? new QualifiedIdentifierExpr(construct.Type.Name.Split('.'), construct.Type.Location)
                                {
                                    ReRootedOnTheSubjectUnion = construct.HolderWrittenByTheRewrite,
                                }
                                : new IdentifierExpr(construct.Type.Name, construct.Type.Location),
                            subject) as Symbol.Variant;
                    var variantHead = _analysis.ConstructType(construct.Type) is null
                        || asVariant is not null && subject is not null
                           && _analysis.VariantDomainOf(subject, typer.InjectionScope)?.Declares(asVariant.Name) == true
                           && ModuleAnalysis.SameType(asVariant.Owner, _analysis.ResolveBaseType(subject)?.Base ?? subject)
                        ? asVariant
                        : null;
                    // A type case destructures through its type's own
                    // fields: `Card { Number: n }` over a `Payment` (#1241, D8).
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
                    // A field over a built-in scalar reads a member of it
                    // (#1249), typed as the member access is.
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
                            // A generic type case's field is read at the
                            // case's own instantiation: `V: T` of a
                            // `Pair<Integer>` is an `Integer`.
                            : typeCase is { TypeArguments.Count: > 0 }
                                ? _analysis.MemberTypeOf(typeCase, name)
                            : fields?.FirstOrDefault(f => f.Name == name) is { } field
                                // A generic union's payload is read at the
                                // instance the arm matches.
                                ? _analysis.BindType(field.Type) is { } fieldType && owner is not null
                                    ? _analysis.Instantiated(fieldType, owner)
                                    : _analysis.BindType(field.Type)
                            : owner is null ? null : _analysis.MemberTypeOf(owner, name);
                        var undeclared = slot is null && name is not null && owner is not null;
                        var start = _holes.Count;
                        // A binder reads the payload field of the instance the
                        // arm matches, as in the call form.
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
                            // The field is the one cause: what its value
                            // pattern cannot type follows from it.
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
                                    ?? $"`{owner!.Type.Name}` declares no field `{name}` to match",
                                    DiagnosticCodes.UndeclaredMember);
                        }
                    }
                    if (headMisfit)
                    {
                        // The head is the one cause: its fields are not the
                        // subject's, so what they cannot type follows from it.
                        for (var i = fieldsStart; i < _holes.Count; i++)
                            _followers.Add(_holes[i].Node);
                        Retract(fieldsStart, _holes.Count);
                        Hole(construct.Type, HeadMisfitMessage(construct.Type, owner!, subject!),
                            DiagnosticCodes.DeclaredTypeMismatch);
                    }
                    else if (scalar is not null && !scalarHeadFits && subject is not null)
                    {
                        // A dead arm is not checked (§3.15.12), and its head
                        // records no meaning either.
                        if (!_deadArm)
                            Hole(construct.Type, $"the arm head `{construct.Type.Format()}` is not the subject's type "
                                + $"`{subject.Type.Format()}`, so it can never match",
                                DiagnosticCodes.DeclaredTypeMismatch);
                    }
                    else if (scalar is not null && scalarResolution is not null)
                    {
                        _typed.RecordScalarPattern(construct,
                            new TypedModule.ScalarPatternMeaning(
                                scalarResolution.Base, subject!, scalarResolution.AliasPath));
                    }
                    if (typeCase is not null)
                        _typed.RecordSymbol(construct.Type, variantHead!);
                    _typed.RecordType(construct.Type, owner);
                    _typed.RecordType(construct, typeCase is not null ? variantHead!.Owner : owner);
                    return;
                }
                // A type case written with its type arguments, `List<Money>`
                // over a `union Amount(Money, List<Money>)` (#1241, D8b).
                // A generic union's case is spelled at the subject's own
                // instantiation: `List<Integer>` over a `Loaded<Integer>` is
                // its case `List<T>`, and `List<String>` there is no case.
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
                            : $"`{UnionCases.NameOf(typeCasePattern.Type)}` is no case of `{subject.Type.Format()}`, so the arm can never match",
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

        /// <summary>
        /// A value whose built-in base does not convert to its slot's
        /// built-in base (guarantee 1): a quotient at a whole number, a text
        /// at a number, a number as a condition. The host refuses each; a rule
        /// that reports it first in the root stays its owner
        /// (<see cref="TypedModule.DiagnosticsBeside"/>).
        /// </summary>
        private (string Code, string Message)? SiblingSlotMisfit(BoundType type, BoundType slot, AstNode node,
            bool aliasConstructor = false)
        {
            if (_typed.IsOperand(node) || typer._equalityComparisons.Contains(node) || LandsPartByPart(node)
                || ConversionLattice.Siblings(type, slot, _analysis) is not { } pair)
                return null;
            if (!aliasConstructor && !_functionArguments.Contains(node)
                && _analysis.ResolveBaseType(type)?.Base is { TypeArguments.Count: 0 } sourceBase
                && _analysis.ResolveBaseType(slot)?.Base is { TypeArguments.Count: 0 } targetBase
                && ConversionLattice.IsNumeric(sourceBase.Type.Name) && ConversionLattice.IsNumeric(targetBase.Type.Name)
                && ConversionLattice.Between(sourceBase, targetBase, _analysis) is not null)
                return null;
            var (_, targetName) = TypeProse.Spellings(type, slot);
            var (sourceAlias, targetAlias) = TypeProse.Spellings(pair.Value, pair.Slot);
            return (_functionArguments.Contains(node) ? DiagnosticCodes.DistinctAliasMixing : DiagnosticCodes.DeclaredTypeMismatch,
                $"`{TrulicExpressionFormatter.Format(node)}` cannot land at `{targetName}`: sibling aliases "
                + $"`{sourceAlias}` and `{targetAlias}` never coerce to each other");
        }

        /// <summary>Whether a value at a slot lands there part by part: an
        /// option or list it builds, or a branch, whose parts its slot judges
        /// one by one, so its own type is neither a misfit nor evidence.</summary>
        private static bool LandsPartByPart(AstNode node) =>
            node is SomeExpr or IfExpr or MatchExpr or TableExpr or Block || ListBuilders.Builds(node);

        private string? ContainerSlotMisfit(BoundType type, BoundType slot, AstNode node)
        {
            if (_typed.IsOperand(node) || typer._rowComparisons.Contains(node)
                || typer._rejectionTargets.Contains(node) || ResultFlow.Branches(node)
                || ConversionLattice.ContainerKindClash(type, slot, _analysis) is not { } clash)
                return null;
            var where = typer.SourceOf(node) is { } source ? $"here by {source}" : "here";
            return $"A value of type `{type.Type.Format()}` cannot fill the `{slot.Type.Format()}` slot required {where}: "
                + $"`{clash.Value.Type.Format()}` and `{clash.Slot.Type.Format()}` have incompatible kinds. "
                + $"Pass a value of type `{slot.Type.Format()}`.";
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
                // Two aliases convert only along one chain: a `Count` is no
                // `Money`, though an `Integer` widens to a `Decimal`.
                return _analysis.DeclarationOf(type) is { Declaration: TypeAliasDecl }
                    && _analysis.DeclarationOf(slot) is { Declaration: TypeAliasDecl }
                    && ConversionLattice.Between(type, slot, _analysis) is null
                    ? (DiagnosticCodes.DeclaredTypeMismatch,
                        $"`{spelled}` is `{type.Type.Format()}`, and this slot is `{slot.Type.Format()}`: "
                        + "an alias converts to its base, never to another alias")
                    : null;
            }
            return value.Name == "Decimal" && held.Name == "Integer"
                ? (DiagnosticCodes.DivisionResultRequiresExactConversion,
                    $"`{spelled}` is `Decimal`, and this slot is `{slot.Type.Format()}`, a whole number; "
                    + "use `.toIntegerExact()` after selecting any required rounding grid")
                : (DiagnosticCodes.ScalarSlotTypeMismatch,
                    $"`{spelled}` is `{type.Type.Format()}`, and this slot is `{slot.Type.Format()}`, which it does not convert to"
                    + (numeric && numericSlot
                        ? ": " + TypeProse.Remedy(value.Name, held.Name) : ""));
        }

        /// <summary>
        /// A value at a payload field of a generic union's instance that the
        /// field's type refuses (#1241, D2): a declared value at a built-in
        /// field, or the reverse, or an unsupported stored-container landing.
        /// Another declaration is <see cref="DeclaredSlotMisfit"/>'s.
        /// </summary>
        private (string Code, string Message)? PayloadSlotMisfit(BoundType type, BoundType slot, AstNode node)
        {
            if (!_payloadSlots.TryGetValue(node, out var source)
                || ConversionLattice.Between(type, slot, _analysis) is not null
                || ConversionLattice.StoredLandsThroughAliases(type, slot, _analysis, resultArms: false))
                return null;
            var lead = $"A value of type `{type.Type.Format()}` cannot fill the `{slot.Type.Format()}` slot required here by {source}: ";
            if (ConversionLattice.KindClash(type, slot, _analysis) is { } clash)
                return clash == ConversionLattice.Clash.NotAnOption
                    ? (_analysis.ResolveBaseType(type)?.Base is { } valueBase && ConversionLattice.IsDeclaredKind(valueBase, _analysis)
                            ? DiagnosticCodes.DeclaredTypeMismatch
                            : DiagnosticCodes.ScalarSlotTypeMismatch,
                        lead + $"`{type.Type.Format()}` is not an option, and nothing wraps a value in `Some`. Write `Some(…)` around it.")
                    : (DiagnosticCodes.DeclaredTypeMismatch,
                        lead + "one is a declared type and the other is built in, and neither converts to the other. "
                        + $"Pass a value of type `{slot.Type.Format()}`.");
            // One built-in container on both sides, of other type arguments:
            // a `Map<Integer, String>` is no `Map<Integer, Integer>`.
            if (_analysis.ResolveBaseType(type)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: "List" or "Map" or "Set" }, TypeArguments.Count: > 0 } valueContainer
                && _analysis.ResolveBaseType(slot)?.Base is { TypeArguments.Count: > 0 } slotContainer
                && valueContainer.Identity == slotContainer.Identity)
                return (DiagnosticCodes.GenericTypeArgumentMismatch,
                    lead + "its type arguments do not permit this stored container landing. "
                    + $"Pass a value of type `{slot.Type.Format()}`.");
            return null;
        }

        /// <summary>
        /// A value of one declaration at a slot of another (TRULIC2147), or
        /// of one instantiation at a slot of another (TRULIC2146), judged by
        /// <see cref="ConversionLattice.Judge"/> at every slot this pass
        /// types: the one owner of declared-slot compatibility. The slot is
        /// bound where it is declared, so a module's own <c>Point</c> at a
        /// field an imported shape types <c>Point</c> is refused. An operand is
        /// the operator's, and a function's or an alias's row expectation
        /// after <c>==</c> is the equality rule's, with the results and items
        /// it holds when it types as a whole
        /// (<see cref="RetractDeclarationHolesHeldBy"/>). A rejection head is
        /// the closed set's, and a value that only holds its results (a
        /// <c>Some</c>, a list builder, a branch) is judged at each of them.
        /// </summary>
        private (string Code, string Message)? DeclaredSlotMisfit(BoundType type, BoundType slot, AstNode node)
        {
            if (_typed.IsOperand(node) || typer._equalityComparisons.Contains(node) || typer._rejectionTargets.Contains(node)
                || node is SomeExpr or IfExpr or MatchExpr or TableExpr or Block || ListBuilders.Builds(node)
                || ConversionLattice.Between(type, slot, _analysis) is not null
                || ConversionLattice.Judge(type, slot, _analysis) is not { } mismatch)
                return null;
            // A stored instance whose type arguments land is rebuilt at the
            // slot's instance (§3.9).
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

        /// <summary>
        /// The refusal of a value at a union slot that converts to two of
        /// its type cases, none of which is its own type (#1241, D8b): the
        /// message names each case and the spelling that picks one. Null
        /// for any other value or slot.
        /// </summary>
        private string? AmbiguousCase(BoundType type, BoundType slot)
        {
            if (ModuleAnalysis.SameType(type, slot)
                || ConversionLattice.TypeCaseFit(type, slot, _analysis) is not
                    { Fit: ConversionLatticePolicy.CaseFit.Variants.Ambiguous, Cases: var cases })
                return null;
            var union = (_analysis.ResolveBaseType(slot)?.Base ?? slot).Type.Name;
            var names = cases.Select(c => $"`{c.Case}`").ToList();
            return $"a `{type.Type.Format()}` converts to {names.Count} cases of `{union}`, "
                + $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}, and is the type of none of them, "
                + $"so nothing picks one: write the case, `{union}.{cases[0].Case}(…)`";
        }

        private static bool IsScalar(string name) =>
            name is "Integer" or "Decimal" or "Rational" or "String" or "Boolean";

        /// <summary>A literal of one built-in scalar at a position of another
        /// that it neither spells nor widens to (#680): a pattern that can
        /// never match.</summary>
        private bool ScalarMisfit(BoundType literal, BoundType? subject, AstNode node) =>
            subject is not null && !ReferenceEquals(literal, subject)
            && _analysis.ResolveBaseType(subject)?.Base is { Identity: BoundTypeIdentity.BuiltIn, TypeArguments.Count: 0 }
            && literal.Identity is BoundTypeIdentity.BuiltIn
            && ConversionLattice.Between(literal, subject, _analysis) is null;

        /// <summary>
        /// What a pattern that cannot fit its position may write instead. It
        /// names no case: which case holds a value, and whether an arm spelled
        /// for it compiles and matches, is the author's to decide in context,
        /// so the help states the structure and that a wildcard broadens the
        /// arm (§3.15.12).
        /// </summary>
        private const string Wildcard = "write `_`, which matches any value at this position and so broadens the arm";

        /// <summary>
        /// The help at a position whose type no literal spells: a union, an
        /// enum, an error or an <c>Option</c>, whose
        /// values are its cases, and a list or a map. Null for any other
        /// position: a scalar is <see cref="ScalarMisfit"/>'s, a shape or an
        /// entity is <c>ForeignVariantPatternAnalyzer</c>'s, and a type
        /// parameter or an untyped position declines.
        /// </summary>
        private string? NoLiteralSpells(BoundType? subject)
        {
            if (subject is null || _analysis.ResolveBaseType(subject)?.Base is not { } position)
                return null;
            var cases = position.Identity is BoundTypeIdentity.BuiltIn { Name: "Option" }
                || _analysis.DeclarationOf(position)?.Declaration is UnionDecl or EnumDecl or ErrorDecl;
            if (cases)
                return $"match a case of `{subject.Type.Format()}`, or {Wildcard}";
            return position.Identity is BoundTypeIdentity.BuiltIn { Name: "List" or "Map" } ? Wildcard : null;
        }

        /// <summary>Whether the union at <paramref name="subject"/> has a type
        /// case (§3.5.3). Its values are then values inside its cases, which a
        /// literal may fill, and a pattern matches a case, whatever this
        /// literal is.</summary>
        private bool IsAUnionOfTypes(BoundType subject)
        {
            if (_analysis.ResolveBaseType(subject)?.Base is not { } position
                || _analysis.VariantDomainOf(position, typer.InjectionScope) is not { } domain)
                return false;
            return domain.HasTypeCases;
        }

        /// <summary>
        /// The refusal of a field <paramref name="name"/> read off a union, an
        /// enum or an error, whose fields its cases hold: this position has no
        /// field to read directly, so a case is matched first. It names no
        /// case, and says so when none holds the field. Null for any other
        /// owner.
        /// </summary>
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
            var spelled = owner.Type.Name;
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

        /// <summary>
        /// The refusal of a record head at a position of another type: another
        /// record's, or a built-in's, which is not a record. A scalar head over
        /// another scalar keeps its own wording.
        /// </summary>
        private string HeadMisfitMessage(TypeRef written, BoundType head, BoundType position)
        {
            var spelled = written.Format();
            var at = position.Type.Format();
            // Two types that spell alike are named with the module of each
            // declared layer, or the message says a type is not itself.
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

        /// <summary>
        /// The refusal of a positional pattern on a type case (§3.5.3). It
        /// names the forms that match the case: the case with a name, its
        /// fields where its type is a record, and a guard over the name. The
        /// name is the one the pattern wrote, where it wrote one.
        /// </summary>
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
            return $"`{head}` is a type case of `{variant.Owner.Type.Format()}`, and a type case has no positional pattern; "
                + $"write `{head} {name}` to bind its value, "
                + (record ? $"`{head} {{ … }}` to match its fields, " : "")
                + $"or `{head} {name} when …` to test it";
        }

        /// <summary>A base-spelled scalar head or aggregate head that cannot
        /// match the position's declared type (#680).</summary>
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
            // A built-in position, a number or an `Option`, holds no record. A
            // union's position is the variant rules' (TRULIC2098, TRULIC2100).
            return _analysis.DeclarationOf(subjectBase) is { Declaration: ShapeDecl or EntityDecl }
                ? !ModuleAnalysis.SameType(headBase, subjectBase)
                : subjectBase.Identity is BoundTypeIdentity.BuiltIn;
        }

        /// <summary>A value a pattern compares the subject with. It is typed
        /// as a value, and it must be a constant: the host matches a constant
        /// only (#880).</summary>
        private void Operand(AstNode operand, BoundType? subject)
        {
            var start = _holes.Count;
            Value(operand, _patternEnv, subject);
            if (NotConstant(operand) is not { } part)
                return;
            // The subject keyword is the one cause, as a named call is: what
            // it cannot type, such as a bare `it` over a function that takes
            // arguments, follows from it.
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

        /// <summary>A part of a pattern that is no constant (#880), refused
        /// unless its arm is one the emitter drops (§3.15.12).</summary>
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

        /// <summary>
        /// The type of the value a case pattern matches, which the name a
        /// <see cref="BindingPattern"/> binds holds (#1241, D16): the
        /// subject for the wildcard, <c>Some</c>, <c>None</c> and a
        /// destructure with no head; the case type of a union's variant or
        /// an error's kind (<see cref="ModuleAnalysis.CaseTypeOf"/>); the
        /// enum for an enum member.
        /// </summary>
        private BoundType? CaseValueType(AstNode matched, BoundType? subject)
        {
            switch (matched)
            {
                case IdentifierExpr { Name: "_" } or SomeExpr or NoneExpr or ConstructExpr { Bare: true }:
                    return subject;
                // `Pair<Integer> p { … }`: the case at the subject's
                // instantiation, which no bare name spells.
                case ConstructExpr { Type: { TypeArgs.Count: > 0 } generic }
                    when GenericTypeCaseHead(generic, subject) is { } named:
                    return named.CaseType ?? named.Case.Owner;
            }
            var head = matched switch
            {
                CallExpr call => call.Target,
                ConstructExpr construct => construct.Type.Name.Contains('.')
                    ? new QualifiedIdentifierExpr(construct.Type.Name.Split('.'), construct.Type.Location)
                    {
                        ReRootedOnTheSubjectUnion = construct.HolderWrittenByTheRewrite,
                    }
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
                && _analysis.ResolveBaseType(subject)?.Base.Type.Name is { } baseName
                && ExpressionTypes.LiteralSpellsBase(literal, baseName))
                return subject;
            return ExpressionTypes.Synthesize(
                literal, new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis);
        }

        private BoundType? ConstantType(AstNode node) =>
            node is LiteralExpr { Kind: not LiteralKind.None } literal ? LiteralType(literal, null) : null;

        private BoundType Boolean(AstNode at) => _analysis.BuiltInType("Boolean", at.Location);

        /// <summary>The <c>Boolean</c> slot of a condition inside a body: an
        /// <c>if</c> condition, or an operand of <c>&amp;&amp;</c>,
        /// <c>||</c> or <c>!</c>. A value of another type there is TRULIC2004
        /// at the condition, by the rule a <c>check</c> condition has (#744).</summary>
        private BoundType Condition(AstNode node, string clause)
        {
            typer._conditions[node] = clause;
            return Boolean(node);
        }

        /// <summary>Type argument <paramref name="index"/> of a built-in
        /// container <paramref name="slot"/> is, through any alias over it.</summary>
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
                    ?? ColorColorStatic(path.Parts, site) ?? ResolvePath(path.Parts, env, site));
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
            // An arrow's target whose head names a state of the block's
            // union builds it, whatever function shares the name, as the
            // rewriter and the emitter build it (#744; Codex 4408041126):
            // its payload is the state's.
            IdentifierExpr id when expected is not null && _targetCalls.TryGetValue(id, out var targetCall)
                && TransitionTargets.ConstructsState(
                    targetCall, name => SlotState(name, expected) is not null,
                    _moduleQualifiers ??= UfcsRewriter.ModuleQualifiers(_module)) =>
                SlotState(id.Name, expected),
            // Anywhere else, a function of the name is the function (probe
            // 763): the call is no construction, whatever the slot.
            // A type case's name called is its type's constructor
            // (`Instant("…")`), whose value enters the case through the
            // slot's conversion, as any value of the type does (#1241, D8).
            IdentifierExpr id when expected is not null && FunctionSymbol(id.Name) is null
                && VariantOf(id.Name, expected) is Symbol.Variant slotted && !IsTypeCase(slotted) => slotted,
            IdentifierExpr id => FunctionSymbol(id.Name) ?? DeclarationNamed(id.Name) ?? VariantOf(id.Name, null),
            QualifiedIdentifierExpr path => AtSubjectInstance(Spelled(path, OwnerQualifiedVariant(path, expected)
                ?? SlotVariant(path.Parts, ValueHead(path.Parts, env, site) ? null : expected)
                ?? ColorColorStatic(path.Parts, site) ?? ResolvePath(path.Parts, env, site)),
                ValueHead(path.Parts, env, site) ? null : expected)
                ?? HiddenQualifiedFunction(path.Parts),
            _ => null,
        };

    /// <summary>
    /// A name read with the type arguments its head spells:
    /// <c>Box&lt;Integer&gt;.Empty</c> is the variant of
    /// <c>Box&lt;Integer&gt;</c> (#1241, D2). Type arguments on any other
    /// name, or of another count than the union declares, name nothing.
    /// </summary>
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

    /// <summary>Whether a written type argument of a dotted name binds no
    /// type (<c>Box&lt;Nope&gt;.Empty</c>): the type check reports the type,
    /// so the name is a cascade here.</summary>
    private bool UnboundHeadArgument(AstNode node) =>
        node is QualifiedIdentifierExpr path && path.HeadTypeArguments.Any(argument => _analysis.BindType(argument) is null);

    /// <summary>Whether a path's head names a value in scope, which shadows
    /// a declaration of the same name: <c>Tier.Gold</c> on an Integer
    /// parameter <c>Tier</c> reads the parameter, never the slot's union.</summary>
    private static bool ValueHead(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env, BoundSite? site) =>
        env.ContainsKey(parts[0]) || site is { } here && (here.Types.ContainsKey(parts[0]) || here.Binders.Contains(parts[0]));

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

    /// <summary>An alias's or a record's rejection written through the holder
    /// in a pattern (<c>Code.Variants.Low =&gt;</c>), which names that
    /// rejection: the host holds it there, and the rewrite writes a handling
    /// arm's rejection in that form. As a value the holder names nothing
    /// (UndefinedReferenceAnalyzer, TRULIC2002).</summary>
    private Symbol.Member? RejectionHolderInAPattern(QualifiedIdentifierExpr path) =>
        path.Parts.Count >= 3
        && string.Equals(path.Parts[^2], "Variants", StringComparison.Ordinal)
        && _analysis.ConstructType(TypeRef.Simple(string.Join(".", path.Parts.Take(path.Parts.Count - 2)))) is { } owner
        && _analysis.DeclaresInlineRejection(owner, path.Parts[^1])
            ? new Symbol.Member(null, path.Parts[^1])
            : null;

    /// <summary>A case of the subject's generic union, read at the
    /// subject's instance, as <see cref="SlotVariant"/> reads a two-part one:
    /// <c>L.Box.Held(v)</c> over a <c>Box&lt;String&gt;</c> binds <c>v</c> as a
    /// <c>String</c>, never as the declaration's open <c>T</c>. A case of any
    /// other union, or one already at an instance, is returned as it is.</summary>
    private Symbol? AtSubjectInstance(Symbol? symbol, BoundType? subject) =>
        symbol is Symbol.Variant { Owner.TypeArguments.Count: 0 } variant
        && subject is not null
        && _analysis.ResolveBaseType(subject)?.Base is { TypeArguments.Count: > 0 } instance
        && _analysis.GenericUnionOf(instance) is not null
        && instance.Identity == (_analysis.ResolveBaseType(variant.Owner)?.Base ?? variant.Owner).Identity
            ? new Symbol.Variant(instance, variant.Name)
            : symbol;

    /// <summary>The owner-qualified spelling <c>Owner.Variants.Variant</c>:
    /// the variant of <c>Owner</c>. A holder the name rewrite wrote
    /// (<see cref="QualifiedIdentifierExpr.ReRootedOnTheSubjectUnion"/>) is
    /// always the holder. An author's spelling that names a case as written
    /// (<see cref="ModuleAnalysis.NamesCaseAsWritten"/>) keeps that reading,
    /// and an enum holds no <c>Variants</c>.</summary>
    private Symbol.Variant? OwnerQualifiedVariant(QualifiedIdentifierExpr path, BoundType? slot)
    {
        var parts = path.Parts;
        var rewritten = path.ReRootedOnTheSubjectUnion;
        if (parts.Count < 3 || !string.Equals(parts[^2], "Variants", StringComparison.Ordinal)
            || !rewritten && _analysis.NamesCaseAsWritten(parts))
            return null;
        IReadOnlyList<string> spelled = [.. parts.Take(parts.Count - 2), parts[^1]];
        return (SlotVariant(spelled, slot)
                ?? ResolvePath(spelled, ImmutableDictionary<string, Symbol>.Empty, null) as Symbol.Variant)
            is { } variant && (rewritten || _analysis.VariantDomainOf(variant.Owner, InjectionScope)?.IsEnum != true)
            ? variant
            : null;
    }

    /// <summary><c>Owner.Variant</c> where the slot's type is the owner, or
    /// an alias along its chain names it: the slot's union, read in the
    /// module that declares it, whatever this module imports. An owner name
    /// that binds another declaration here (a local <c>Status</c> beside the
    /// slot's imported one) names that declaration, not the slot's.</summary>
    private Symbol.Variant? SlotVariant(IReadOnlyList<string> parts, BoundType? slot)
    {
        var here = parts.Count == 2 ? _analysis.BindType(TypeRef.Simple(parts[0])) : null;
        if (parts.Count != 2 || slot is null
            || _analysis.ResolveBaseType(slot) is not { } resolved
            || !resolved.AliasPath.Append(resolved.Base).Any(step => string.Equals(step.Type.Name, parts[0], StringComparison.Ordinal)
                && (here is null || here.Identity == step.Identity))
            || _analysis.VariantDomainOf(slot, InjectionScope) is not { } domain
            || !domain.Declares(parts[1]))
            return null;
        return new Symbol.Variant(resolved.Base, parts[1]);
    }

    /// <summary>The variant of the union a value's type names or wraps, at
    /// any depth: <c>Status.Ready</c> on a parameter <c>Status</c> of type
    /// <c>Option&lt;Status&gt;</c> is a variant of <c>Status</c>, not of the
    /// option.</summary>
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

    /// <summary>The static reading of <c>Head.Member</c> on a value whose
    /// name spells its type (Color Color): a variant of the type's union, or
    /// a built-in value or constructor of the type.</summary>
    private Symbol? ColorColorStatic(IReadOnlyList<string> parts, BoundSite? site)
    {
        if (parts.Count != 2 || site is not { } here
            || !here.Types.TryGetValue(parts[0], out var headType))
            return null;
        switch (ColorColorCalls.StaticReading(parts[0], parts[1], headType, _analysis))
        {
            case ColorColorCalls.StaticMember.Variant when _analysis.BindType(headType) is { } owner:
                return WrappedVariant(parts, owner, 0) ?? new Symbol.Variant(_analysis.ResolveBaseType(owner)?.Base ?? owner, parts[1]);
            case ColorColorCalls.StaticMember.Value or ColorColorCalls.StaticMember.Constructor:
                return new Symbol.BuiltIn(parts[0] + "." + parts[1]);
            default:
                return null;
        }
    }

    /// <summary>The type a local binding holds, as the table records it.</summary>
    private BoundType? BindingType(Symbol symbol) => symbol switch
    {
        Symbol.ArmBinder binder => _typed.TypeOf(binder.Binder),
        Symbol.Let let => _typed.TypeOf(let.Statement),
        Symbol.LambdaParam parameter => _typed.TryGetLambdaParameter(parameter.Lambda, out var type) ? type : null,
        _ => null,
    };

    /// <summary>
    /// Why a value path that reads members off a case does not type, or null
    /// where it does (<see cref="ModuleAnalysis.CaseMemberReadOf"/>). A member
    /// the case's value lacks has no message here: the member rule reports it
    /// at the member (TRULIC2123). An intrinsic that does not type on the
    /// value before it, followed by more members, is the value up to it that
    /// cannot be inferred, as that value alone is. A case of a generic union
    /// that names no instance and that nothing pins is the variant's own
    /// refusal (§3.15). The case is the one the binder reads in the path
    /// (<see cref="TypedModule.PathPrefixCaseOf"/>).
    /// </summary>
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

    /// <summary>The members read after an alias's or a record's inline
    /// rejection (<c>Code.Low.Text</c>), judged over its owner's value as the
    /// members after a case are: a member it lacks, or an intrinsic that does
    /// not type before another member, refuses the value.</summary>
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

    private Symbol? ResolvePath(IReadOnlyList<string> parts, ImmutableDictionary<string, Symbol> env, BoundSite? site)
    {
        if (parts.Count == 0) return null;
        var head = parts[0];
        if (parts.Count >= 3 && ColorColorStatic([parts[0], parts[1]], site) is Symbol.BuiltIn
            && ExpressionTypes.Synthesize(
                new QualifiedIdentifierExpr([parts[0], parts[1]], new SourceLocation(0, 0)),
                new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis) is { } staticValue)
        {
            var reached = staticValue;
            for (var i = 2; i < parts.Count - 1 && reached is not null; i++)
                reached = _analysis.MemberTypeOf(reached, parts[i]);
            reached ??= ExpressionTypes.Synthesize(
                new QualifiedIdentifierExpr([.. parts.Take(parts.Count - 1)], new SourceLocation(0, 0)),
                new Dictionary<string, string>(), new Dictionary<string, TypeRef>(), null, _analysis);
            return new Symbol.Member(reached, parts[^1]);
        }
        if (env.ContainsKey(head) || site is { } here && here.Binders.Contains(head))
        {
            var owner = site is { } at
                ? ExpressionTypes.Synthesize(
                    parts.Count == 2
                        ? new IdentifierExpr(head, new SourceLocation(0, 0))
                        : new QualifiedIdentifierExpr([.. parts.Take(parts.Count - 1)], new SourceLocation(0, 0)),
                    at.Scope, at.Types, at.BoundTypes, _analysis, at.Binders)
                : null;
            // A value whose name spells a built-in type (`Bytes: Integer`)
            // is still the value: its declared type is the owner.
            var headType = env.TryGetValue(head, out var headSymbol) ? BindingType(headSymbol)
                : site is { } declaredAt && declaredAt.Types.TryGetValue(head, out var declaredHead) ? _analysis.BindType(declaredHead)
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
        // An import qualifier that exports the function names the function,
        // whatever local union shares its name: that is what the emitter
        // lowers (#839).
        if (QualifiedFunctions.TryGetValue(string.Join(".", parts), out var qualifiedFunction))
            return qualifiedFunction is null ? null : new Symbol.Declaration(qualifiedFunction, last);
        if (_analysis.ConstructType(TypeRef.Simple(prefix)) is { } ownerType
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
        // A segment after a declared type names something only where it is
        // one of the type's cases, nested types, functions or examples, which
        // a branch above reads, or a rejection its alias or record checks
        // declare (`Code.Low`); any other names nothing (`Color.Nope.Red`,
        // `Point.Nope`), as a value and as a pattern, whatever follows it.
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

    /// <summary>The function a bare call names: this module's own, else the
    /// one an import brings in (<see cref="ImportBindings.Brings"/>).</summary>
    private Symbol.Declaration? FunctionSymbol(string name)
    {
        if (!Functions.TryGetValue(name, out var candidates)) return null;
        var own = candidates.FirstOrDefault(c => string.Equals(c.Module, _module.Name, StringComparison.Ordinal));
        if (own.Function is not null) return new Symbol.Declaration(own.Module, name);
        var imported = candidates.Where(c => _module.Imports.Any(import =>
            string.Equals(import.ModulePath, c.Module, StringComparison.Ordinal)
            && ImportBindings.Brings(import, c.Function))).ToList();
        // A function no import reaches names nothing here: an import can make
        // code an error, never give it a meaning its absence does not (D15).
        return imported.Count == 1 ? new Symbol.Declaration(imported[0].Module, name) : null;
    }

    /// <summary>Whether <paramref name="declaration"/> names another module's
    /// private function: a call of it is refused (TRULIC2176) and has no
    /// type.</summary>
    private bool NamesAHiddenFunction(Symbol.Declaration declaration) =>
        !string.Equals(declaration.Module, _module.Name, StringComparison.Ordinal)
        && FunctionNamed(declaration.Module, declaration.Name) is { } function
        && !function.Visibility.IsImportable();

    private Dictionary<string, string?>? _qualifiedFunctions;

    private Dictionary<string, string>? _hiddenQualifiedFunctions;

    /// <summary>The module each qualified function spelling reaches: every
    /// qualifier of each import (<see cref="ImportBindings.QualifiersOf"/>)
    /// before each function the import admits. A spelling two modules claim
    /// maps to null.</summary>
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
                    // A selective name binds the type where the module
                    // declares one by that name, and not the function.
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

    /// <summary>The private function of another module a qualified call
    /// names where nothing else answers the spelling
    /// (<see cref="ImportBindings.Hides"/>), so the call is refused as private
    /// (TRULIC2176). A bare call that names only one is refused by the
    /// symbol table (<see cref="SymbolTable.PrivateDeclarationSpelled"/>).</summary>
    private Symbol.Declaration? HiddenQualifiedFunction(IReadOnlyList<string> parts)
    {
        _ = QualifiedFunctions;
        return _hiddenQualifiedFunctions!.TryGetValue(string.Join(".", parts), out var module)
            ? new Symbol.Declaration(module, parts[^1])
            : null;
    }

    /// <summary>The function <paramref name="name"/> that
    /// <paramref name="module"/> declares, or null.</summary>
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

    /// <summary>
    /// A subject member spelled like a variant of the union its slot asks
    /// for (#1353): <c>Text</c> in <c>Kind: == Text</c>, where <c>Kind</c> is
    /// a <c>Markup</c> with a case <c>Text</c>. The slot decides, as for any
    /// bare variant (§3.5.1): the variant, unless the member fills the slot
    /// too, which is two readings (<see cref="DiagnosticCodes.SubjectMemberOrVariant"/>).
    /// Null when the name is no subject member or the slot declares no such
    /// case.
    /// </summary>
    private (Symbol.Variant? Variant, bool Fits)? SubjectMemberReading(string name, Symbol bound, BoundType? slot)
    {
        if (bound is not Symbol.Field || _subjectMembers is null || !_subjectMembers.TryGetValue(name, out var member)
            || slot is null || _analysis.VariantDomainOf(slot, InjectionScope) is not { } domain || !domain.Declares(name))
            return null;
        var variant = new Symbol.Variant(_analysis.ResolveBaseType(slot)?.Base ?? slot, name);
        var fits = _analysis.BindType(member) is { } memberType
            && _analysis.ResolveBaseType(memberType)?.Base is { } memberBase
            && ModuleAnalysis.SameType(memberBase, variant.Owner);
        return (variant, fits);
    }

    /// <summary>Whether <paramref name="name"/> reads a subject member that
    /// a visible variant also spells, so its slot decides which it is.</summary>
    private bool SubjectMemberSpelledLikeAVariant(string name, ImmutableDictionary<string, Symbol> env) =>
        ReadsSubjectMember(name, env) && VisibleVariantOwners(name).Count > 0;

    /// <summary>Whether <paramref name="name"/> reads a member of the current
    /// predicate's subject, with no inner binder taking the name.</summary>
    private bool ReadsSubjectMember(string name, ImmutableDictionary<string, Symbol> env) =>
        _subjectMembers?.ContainsKey(name) == true
        && env.TryGetValue(name, out var bound) && bound is Symbol.Field;

    /// <summary>The variant a bare name denotes: the one the slot's union
    /// declares, else the one visible union that declares it inline. A type
    /// case is the union's only at the union's slot.</summary>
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

    /// <summary>The inline state <paramref name="name"/> of the slot's own
    /// union, or null: a type case's name called is its type's constructor
    /// (#1241, D8).</summary>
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
                    // Another module's private union or error answers only the
                    // cases the module's case candidates keep
                    // (VariantDomainIndex.CaseCandidates).
                    var foreignPrivate = !string.Equals(visible.Name, _module.Name, StringComparison.Ordinal)
                        && !VisibilityRules.IsImportable(declaration);
                    // A private name that binds to another declaration (#1459)
                    // is that declaration's, which its own turn indexes.
                    if (owner is null || _analysis.BindType(TypeRef.Simple(owner)) is not { } type
                        || foreignPrivate && type.Identity is BoundTypeIdentity.Declared { ModuleName: var boundModule }
                            && !string.Equals(boundModule, visible.Name, StringComparison.Ordinal)
                        || !seen.Add(type.Identity)
                        || _analysis.VariantDomainOf(type, InjectionScope) is not { } domain)
                        continue;
                    // A type case is named by its type, and a call of that
                    // name is the type's own value (`Instant("…")`): it
                    // enters the case only at a slot of its union, which
                    // VariantOf reads before this index (#1241, D8).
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

    /// <summary>The built-in error unions that declare a kind, where no
    /// declared union does. A transition row's <c>NotAllowed</c> is the
    /// block's own refusal, not a member of any union (#744).</summary>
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
