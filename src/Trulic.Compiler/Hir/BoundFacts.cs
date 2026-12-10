using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;

namespace Trulic.Compiler.Hir;

/// <summary>What the binder's typing pass decides at each node of a module: types, conversions, slots, symbols, joins
/// and the holes it leaves. A fact is kept on the node the pass typed and, through <see cref="NodeTable{T}"/>, at that
/// node's place, so a copy of the node that a decorating clause or a <c>self.</c> field read shares reads it too.</summary>
internal sealed class BoundFacts
{
    private readonly NodeTable<BoundType?> _types = new();
    private readonly NodeTable<Conversion> _conversions = new();
    private readonly NodeTable<Symbol> _symbols = new();
    private readonly NodeTable<BoundType> _slots = new();
    private readonly Dictionary<SiteKey, Symbol> _pathHeadsAt = new();
    private readonly NodeTable<BoundType?> _lambdaParameters = new();
    private readonly Dictionary<(SourceLocation At, int Parts), BoundType> _pathPrefixes = new();
    private readonly Dictionary<SourceLocation, (int Parts, Symbol.Variant Case)> _pathPrefixCases = new();
    private readonly Dictionary<SourceLocation, int> _caseMemberLacks = new();
    private readonly HashSet<SourceLocation> _rejectionHeads = new();
    private readonly Dictionary<SourceLocation, (int Parts, BoundTypeIdentity.Declared Owner)> _pathPrefixRejections = new();
    private readonly NodeTable<BoundType> _receivers = new();
    private readonly List<(Diagnostic Diagnostic, AstNode Root, IReadOnlyList<AstNode> Causes, bool BesideJoins, AstNode? BranchJoin)> _holes = [];
    private readonly NodeTable<Hole> _holeNodes = new();
    private readonly Dictionary<FieldAssignment, BoundType?> _fieldOwners = new(ByReference.Instance);

    private readonly BoundFacts? _primary;
    private readonly BoundFacts? _fallback;
    private readonly HashSet<AstNode>? _primaryOnlyNodes;

    internal BoundFacts(ModuleDecl module) => Module = module;

    private BoundFacts(
        ModuleDecl module,
        BoundFacts primary,
        BoundFacts fallback,
        HashSet<AstNode>? primaryOnlyNodes)
    {
        Module = module;
        _primary = primary;
        _fallback = fallback;
        _primaryOnlyNodes = primaryOnlyNodes;
    }

    internal static BoundFacts CreateOverlay(
        ModuleDecl module,
        BoundFacts primary,
        BoundFacts fallback,
        HashSet<AstNode>? primaryOnlyNodes = null) =>
        new(module, primary, fallback, primaryOnlyNodes);

    private bool AllowsFallback(AstNode node) =>
        _fallback is not null && (_primaryOnlyNodes is null || !_primaryOnlyNodes.Contains(node));

    internal ModuleDecl Module { get; }

    internal IEnumerable<Diagnostic> Diagnostics => _holes.Select(hole => hole.Diagnostic);

    internal IEnumerable<(Diagnostic Diagnostic, AstNode? BranchJoin)> DiagnosticsBeside(IReadOnlyList<Diagnostic> errors, ModuleAnalysis analysis) =>
        _holes.Where(hole => !errors.Any(error => hole.Causes.Any(cause => Within(error.Location, cause)
                && !(hole.BesideJoins && (IsJoinRefusal(error, cause)
                    || InAnotherResult(error, hole.Diagnostic.Location, cause, errors, analysis))))))
            .Select(hole => (hole.Diagnostic, hole.BranchJoin));

    private bool IsJoinRefusal(Diagnostic error, AstNode within)
    {
        _joinRefusals ??= [.. _joins.Select(entry => DisagreementAt(entry.Key, entry.Value.Disagreement)).OfType<BranchDisagreement>()
            .Select(disagreement => (disagreement.Result.Location, disagreement.Mismatch switch
            {
                null => DiagnosticCodes.ScalarSlotTypeMismatch,
                { Kind: ConversionLattice.Misfit.TypeArguments } => DiagnosticCodes.GenericTypeArgumentMismatch,
                _ => DiagnosticCodes.DeclaredTypeMismatch,
            }))];
        return _joinRefusals.Contains((error.Location, error.Code))
            || error.Code == DiagnosticCodes.ListLiteralNeedsElementType && MixedListAt(within, error.Location);
    }

    private bool InAnotherResult(Diagnostic error, SourceLocation hole, AstNode within, IReadOnlyList<Diagnostic> errors,
        ModuleAnalysis analysis)
    {
        var errorLocation = error.Location;
        IReadOnlyList<AstNode>? ResultsOf(AstNode node) => node switch
        {
            ListExpr { Elements.Count: > 1 } list when error.Code == DiagnosticCodes.IntegerCheckOutOfRange
                || SlotAt(list) is null && errors.Any(other =>
                    other.Code == DiagnosticCodes.ListLiteralNeedsElementType && other.Location == list.Location) => list.Elements,
            ConstructExpr { Assignments.Count: > 1 } construct when error.Code == DiagnosticCodes.IntegerCheckOutOfRange
                => construct.Assignments.Select(assignment => assignment.Value).ToList(),
            CallExpr { Arguments.Count: > 1 } call when error.Code == DiagnosticCodes.IntegerCheckOutOfRange
                => call.Arguments,
            _ when JoinEntry(node) is { } entry && DisagreementAt(node, entry.Disagreement) is { } disagreement
                && errors.Any(other => other.Location == disagreement.Result.Location) => [.. HirTyping.BranchResults(node)],
            _ => null,
        };
        IReadOnlyList<AstNode>? Disagreeing(AstNode branch)
        {
            if (!ResultFlow.Branches(branch)) return null;
            var inner = HirTyping.BranchResults(branch).ToList();
            var joined = HirTyping.JoinTypes(inner, TypeOf, this, analysis);
            var types = inner.Select(result => joined is not null && joined.TryGetValue(result, out var type) ? type : TypeOf(result)).ToList();
            return types is [{ } first, _, ..] && types.All(type => type is not null)
                && types.Any(type => !ModuleAnalysis.SameType(type!, first)) ? inner : null;
        }
        for (var results = ResultsOf(within); results is not null
             && results.FirstOrDefault(result => Within(errorLocation, result)) is { } errorIn
             && results.FirstOrDefault(result => Within(hole, result)) is { } holeIn;)
        {
            if (!ReferenceEquals(errorIn, holeIn))
                return true;
            results = Disagreeing(holeIn);
        }
        return (within.End is null || Within(errorLocation, within) && Within(hole, within))
            && AstWalk.Children(within).Any(child => InAnotherResult(error, hole, child, errors, analysis));
    }

    private bool MixedListAt(AstNode node, SourceLocation at) =>
        node is ListExpr { Elements.Count: > 1 } list && list.Location == at && SlotAt(list) is null
        || (node.End is null || Within(at, node)) && AstWalk.Children(node).Any(child => MixedListAt(child, at));

    private HashSet<(SourceLocation, string)>? _joinRefusals;

    internal sealed record Hole(bool Cascade, IReadOnlyList<AstNode> Causes);

    internal Hole? HoleAt(AstNode node) =>
        _primary is not null
            ? _primary.HoleAt(node) ?? (AllowsFallback(node) ? _fallback!.HoleAt(node) : null)
            : _holeNodes.TryGetValue(node, out var hole) ? hole : null;

    internal LetStatement? LetReadBy(AstNode node) =>
        (SymbolOf(node) as Symbol.Let
            ?? (node is QualifiedIdentifierExpr path ? PathHeadSymbolOf(path) as Symbol.Let : null))?.Statement;

    internal bool HasSiblingRefusalBelow(AstNode node, ModuleAnalysis analysis) =>
        HasSiblingRefusalBelow(node, analysis, new HashSet<AstNode>(ByReference.Instance));

    private bool HasSiblingRefusalBelow(AstNode node, ModuleAnalysis analysis, HashSet<AstNode> seen)
    {
        if (!seen.Add(node)) return false;
        var binding = LetReadBy(node);
        return JoinAt(node)?.RefusedSiblings == true
        || HoleAt(node) is not null && TypeOf(node) is { } source
            && (MisfitSlotAt(node) ?? SlotAt(node)) is { } slot
            && ConversionLattice.Siblings(source, slot, analysis) is not null
        || binding is not null && HasSiblingRefusalBelow(binding.Value, analysis, seen)
        || AstWalk.EvaluatedChildren(node).Any(child => HasSiblingRefusalBelow(child, analysis, seen));
    }

    internal bool HasChildSiblingRefusal(AstNode node, ModuleAnalysis analysis) =>
        AstWalk.EvaluatedChildren(node).Any(child => HasSiblingRefusalBelow(child, analysis));

    internal void RecordHole(AstNode node, Hole hole)
    {
        _holeNodes.Set(node, hole);
    }


    internal Hole? HoleAtPlace(AstNode node) =>
        _primary is not null
            ? _primary.HoleAtPlace(node) ?? (AllowsFallback(node) ? _fallback!.HoleAtPlace(node) : null)
            : HoleAt(node) ?? (_holeNodes.TryGetAt((node), out var hole) ? hole : null);

    internal bool TryGetFieldOwner(FieldAssignment field, out BoundType? owner)
    {
        if (_primary is not null)
        {
            if (_primary.TryGetFieldOwner(field, out owner)) return true;
            return AllowsFallback(field) && _fallback!.TryGetFieldOwner(field, out owner);
        }
        return _fieldOwners.TryGetValue(field, out owner);
    }

    internal void RecordFieldOwner(FieldAssignment field, BoundType? owner) => _fieldOwners[field] = owner;

    private static bool Within(SourceLocation at, AstNode root)
    {
        var end = root.End ?? root.Location;
        return Compare(at, root.Location) >= 0 && Compare(at, end) <= 0;
    }

    private static int Compare(SourceLocation a, SourceLocation b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

    internal bool TryGetType(AstNode node, out BoundType? type)
    {
        if (_primary is not null)
        {
            if (_primary.TryGetType(node, out type)) return true;
            return AllowsFallback(node) && _fallback!.TryGetType(node, out type);
        }
        if (_types.TryGetValue(node, out type)) return true;
        return _types.TryGetAt((node), out type);
    }

    internal BoundType? RecordedTypeOf(AstNode node) =>
        _primary is not null
            ? _primary.RecordedTypeOf(node) ?? (AllowsFallback(node) ? _fallback!.RecordedTypeOf(node) : null)
            : _types.TryGetValue(node, out var type) ? type : null;

    internal BoundType? TypeOf(AstNode node) =>
        TryGetType(node, out var type) ? type : null;

    internal Conversion ConversionAt(AstNode node)
    {
        if (_primary is not null)
        {
            if (_primary.HasConversionEntry(node)) return _primary.ConversionAt(node);
            return AllowsFallback(node) ? _fallback!.ConversionAt(node) : Conversion.None.Instance;
        }
        return _conversions.TryGetValue(node, out var conversion)
            ? conversion
            : _conversions.TryGetAt((node), out conversion)
                ? conversion
                : Conversion.None.Instance;
    }

    internal Conversion? RecordedConversionOf(AstNode node) =>
        _primary is not null
            ? _primary.RecordedConversionOf(node) ?? (AllowsFallback(node) ? _fallback!.RecordedConversionOf(node) : null)
            : _conversions.TryGetValue(node, out var conversion) ? conversion : null;

    internal BoundType? SlotAt(AstNode node) =>
        _primary is not null
            ? _primary.SlotAt(node) ?? (AllowsFallback(node) ? _fallback!.SlotAt(node) : null)
            : _slots.TryGetValue(node, out var slot)
                ? slot
                : _slots.TryGetAt((node), out slot) ? slot : null;

    internal BoundType? ComparisonSlotAt(AstNode node) => SlotAt(node) ?? MisfitSlotAt(node);

    internal Conversion? ConversionChecked(AstNode node, BoundType source, BoundType target) =>
        SlotAt(node) is { } slot && ModuleAnalysis.SameType(slot, target)
        && TypeOf(node) is { } type && ModuleAnalysis.SameType(type, source)
            ? ConversionAt(node)
            : null;

    internal sealed record ResultAt(AstNode Node, BoundType? Type, BoundType Slot);

    internal IReadOnlyList<ResultAt> ResultsAt(
        AstNode value, BoundType slot, ModuleAnalysis analysis, bool expandListBuilders = false)
    {
        var results = new List<ResultAt>();
        Gather(value, slot);
        return results;

        void Gather(AstNode part, BoundType partSlot)
        {
            if (ResultFlow.Branches(part))
            {
                foreach (var leaf in ResultFlow.Leaves(part))
                    Gather(leaf, partSlot);
                return;
            }
            var node = part is ExprStatement { Expression: var expression } ? expression : part;
            var expandList = expandListBuilders
                && partSlot.Identity is BoundTypeIdentity.BuiltIn { Name: "List" }
                && ListBuilders.Builds(node);
            if ((expandList || ResultFlow.BranchesBelow(node)) && analysis.ResolveBaseType(partSlot)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: var container }, TypeArguments: [var argument] })
            {
                if (container == "Option" && node is SomeExpr some)
                {
                    Gather(some.Value, argument);
                    return;
                }
                if (container == "List" && ListBuilders.Builds(node))
                {
                    if (node is ListExpr literal)
                        foreach (var item in literal.Elements)
                            Gather(item, argument);
                    else if (ListBuilders.AddedTo(node) is var (receiver, added))
                    {
                        Gather(receiver, partSlot);
                        Gather(added, argument);
                    }
                    else if (node is CallExpr { Arguments: [var repeated, _] })
                        Gather(repeated, argument);
                    return;
                }
                if (container == "List" && ResultFlow.ElementCallbackBody(node) is { } body)
                {
                    Gather(body, argument);
                    return;
                }
            }
            results.Add(new ResultAt(node, TypeOf(node), partSlot));
        }
    }

    internal bool HasConversionEntry(AstNode node) =>
        _primary is not null
            ? _primary.HasConversionEntry(node) || (AllowsFallback(node) && _fallback!.HasConversionEntry(node))
            : _conversions.ContainsKey(node) || _conversions.ContainsAt((node));

    internal Symbol? SymbolOf(AstNode name) =>
        _primary is not null
            ? _primary.SymbolOf(name) ?? (AllowsFallback(name) ? _fallback!.SymbolOf(name) : null)
            : _symbols.TryGetValue(name, out var symbol)
                ? symbol
                : _symbols.TryGetAt((name), out symbol) ? symbol : null;

    internal IEnumerable<(AstNode Node, Symbol Symbol)> ResolvedNames =>
        _primary is not null
            ? _primary.ResolvedNames.Concat(_fallback!.ResolvedNames)
            : _symbols.Select(entry => (entry.Key, entry.Value));

    internal IEnumerable<(ConstructExpr Node, BoundType Type)> TypedConstructions =>
        _primary is not null
            ? _primary.TypedConstructions.Concat(_fallback!.TypedConstructions)
            : _types.Where(entry => entry.Key is ConstructExpr && entry.Value is not null)
                .Select(entry => ((ConstructExpr)entry.Key, entry.Value!));

    internal IEnumerable<BoundType> ReferencedTypes =>
        _primary is not null
            ? _primary.ReferencedTypes.Concat(_fallback!.ReferencedTypes)
            : _types.Values.OfType<BoundType>().Concat(_slots.Values)
                .Concat(_patternSlots.Values.OfType<BoundType>()).Concat(_receivers.Values)
                .Concat(_pathPrefixes.Values).Concat(_fieldOwners.Values.OfType<BoundType>())
                .Concat(_symbols.Values.Concat(_pathHeadsAt.Values).Select(symbol => symbol switch
                {
                    Symbol.Variant variant => variant.Owner,
                    Symbol.Example example => example.Owner,
                    Symbol.Member member => member.Owner,
                    Symbol.Transition transition => transition.Owner,
                    _ => null,
                }).OfType<BoundType>());

    internal bool TryGetLambdaParameter(LambdaExpr lambda, out BoundType? type)
    {
        if (_primary is not null)
        {
            if (_primary.TryGetLambdaParameter(lambda, out type)) return true;
            return AllowsFallback(lambda) && _fallback!.TryGetLambdaParameter(lambda, out type);
        }
        return _lambdaParameters.TryGetValue(lambda, out type)
            || _lambdaParameters.TryGetAt((lambda), out type);
    }

    internal void RecordLetScope(SourceLocation let, string name, TypeRef? type) => _letScopes[(let, name)] = type;

    internal bool TryGetLetScope(SourceLocation let, string name, out TypeRef? type)
    {
        if (_primary is not null)
        {
            if (_primary.TryGetLetScope(let, name, out type)) return true;
            return _fallback is not null && _fallback.TryGetLetScope(let, name, out type);
        }
        return _letScopes.TryGetValue((let, name), out type);
    }

    private readonly Dictionary<(SourceLocation, string), TypeRef?> _letScopes = new();

    internal void RecordType(AstNode node, BoundType? type)
    {
        _types.Set(node, type);
    }

    private readonly Dictionary<AstNode, RejectionHandling> _handlings = new(ByReference.Instance);

    /// <summary>Records the rejection handling a <c>match</c> over a rejecting call takes: the form a rewrite marked
    /// on it, or the form its callee's contract gives an unmarked one.</summary>
    internal void RecordHandling(MatchExpr match, RejectionHandling handling) => _handlings[match] = handling;

    internal RejectionHandling? HandlingOf(MatchExpr match) =>
        _primary is not null
            ? _primary.HandlingOf(match) ?? (AllowsFallback(match) ? _fallback!.HandlingOf(match) : null)
            : _handlings.TryGetValue(match, out var handling) ? handling : null;

    private readonly NodeTable<BoundType?> _patternSlots = new();

    internal BoundType? PatternSlotOf(AstNode node) =>
        _primary is not null
            ? _primary.PatternSlotOf(node) ?? (AllowsFallback(node) ? _fallback!.PatternSlotOf(node) : null)
            : _patternSlots.TryGetValue(node, out var slot)
                ? slot
                : _patternSlots.TryGetAt((node), out slot) ? slot : null;

    internal bool FollowsARefusedPattern(AstNode binder) =>
        _primary is not null
            ? _primary.FollowsARefusedPattern(binder) || (AllowsFallback(binder) && _fallback!.FollowsARefusedPattern(binder))
            : _refusedPatternBinders.Contains(binder);

    internal void RecordRefusedPatternBinder(AstNode binder) => _refusedPatternBinders.Add(binder);

    private readonly HashSet<AstNode> _refusedPatternBinders = new(ByReference.Instance);

    internal void RecordPatternSlot(AstNode node, BoundType? slot)
    {
        _patternSlots.Set(node, slot);
    }

    internal sealed record ScalarPatternMeaning(
        BoundType Scalar,
        BoundType Position,
        IReadOnlyList<BoundType> AliasPath);

    private readonly NodeTable<ScalarPatternMeaning> _scalarPatterns = new();

    internal ScalarPatternMeaning? ScalarPatternOf(AstNode pattern) =>
        _primary is not null
            ? _primary.ScalarPatternOf(pattern) ?? (AllowsFallback(pattern) ? _fallback!.ScalarPatternOf(pattern) : null)
            : _scalarPatterns.TryGetValue(pattern, out var meaning)
                ? meaning
                : _scalarPatterns.TryGetAt((pattern), out meaning) ? meaning : null;

    internal void RecordScalarPattern(AstNode pattern, ScalarPatternMeaning meaning)
    {
        _scalarPatterns.Set(pattern, meaning);
    }

    internal void RecordTransient(AstNode node, BoundType type) => _types[node] = type;

    private readonly HashSet<AstNode> _usedAtTwoTypes = new(ByReference.Instance);

    internal void RecordUsedAtTwoTypes(AstNode value) => _usedAtTwoTypes.Add(value);

    internal bool UsedAtTwoTypes(AstNode value) =>
        _primary is not null
            ? _primary.UsedAtTwoTypes(value) || (AllowsFallback(value) && _fallback!.UsedAtTwoTypes(value))
            : _usedAtTwoTypes.Contains(value);

    private readonly NodeSet _operands = new();

    internal void RecordOperand(AstNode operand)
    {
        _operands.Include(operand);
    }

    internal bool IsOperand(AstNode node) =>
        _primary is not null
            ? _primary.IsOperand(node) || (AllowsFallback(node) && _fallback!.IsOperand(node))
            : _operands.Contains(node) || _operands.ContainsAt((node));

    private readonly NodeSet _ownTypeSeeds = new();

    internal void RecordOwnTypeSeed(AstNode seed)
    {
        _ownTypeSeeds.Include(seed);
    }

    internal bool IsOwnTypeSeed(AstNode node) =>
        _primary is not null
            ? _primary.IsOwnTypeSeed(node) || (AllowsFallback(node) && _fallback!.IsOwnTypeSeed(node))
            : _ownTypeSeeds.Contains(node) || _ownTypeSeeds.ContainsAt((node));

    private readonly NodeSet _mappedResults = new();

    internal void RecordMappedResult(AstNode result)
    {
        _mappedResults.Include(result);
    }

    internal bool IsMappedResult(AstNode node) =>
        _primary is not null
            ? _primary.IsMappedResult(node) || (AllowsFallback(node) && _fallback!.IsMappedResult(node))
            : _mappedResults.Contains(node) || _mappedResults.ContainsAt((node));

    private readonly NodeTable<BoundType> _pins = new();

    internal void RecordPin(LetStatement let, BoundType type)
    {
        _pins.Set(let, type);
        _pinnedValues.Add(let.Value);
    }


    private readonly HashSet<AstNode> _pinnedValues = new(ByReference.Instance);

    internal bool IsPinnedValue(AstNode value) =>
        _primary is not null
            ? _primary.IsPinnedValue(value) || (AllowsFallback(value) && _fallback!.IsPinnedValue(value))
            : _pinnedValues.Contains(value);

    internal BoundType? PinOf(LetStatement let) =>
        _primary is not null
            ? _primary.PinOf(let) ?? (AllowsFallback(let) ? _fallback!.PinOf(let) : null)
            : _pins.TryGetValue(let, out var type) || _pins.TryGetAt((let), out type) ? type : null;

    internal void ForgetTransient(AstNode node) => _types.Remove(node);

    internal void ForgetRound(AstNode node)
    {
        _types.Forget(node);
        _unslottedLists.Remove(SiteKey.Of(node));
        ForgetJoin(node);
        _readMerges.Remove(SiteKey.Of(node));
        _usedAtTwoTypes.Remove(node);
        _refusedPatternBinders.Remove(node);
        if (node is not LetStatement let) return;
        _pins.Forget(let);
        _pinnedValues.Remove(let.Value);
    }

    private readonly NodeSet _unwraps = new();

    internal bool Unwraps(AstNode node) =>
        _primary is not null
            ? _primary.Unwraps(node) || (AllowsFallback(node) && _fallback!.Unwraps(node))
            : _unwraps.Contains(node) || _unwraps.ContainsAt((node));

    internal void RecordUnwrap(AstNode node, bool unwraps)
    {
        if (unwraps)
        {
            _unwraps.Include(node);
        }
        else
        {
            _unwraps.Forget(node);
        }
    }

    internal void RecordConversion(AstNode node, Conversion conversion, BoundType? slot = null)
    {
        _conversions.Set(node, conversion);
        if (slot is null)
        {
            _slots.Forget(node);
            return;
        }
        _slots.Set(node, slot);
    }

    internal BoundType? MisfitSlotAt(AstNode node) =>
        _primary is not null
            ? _primary.MisfitSlotAt(node) ?? (AllowsFallback(node) ? _fallback!.MisfitSlotAt(node) : null)
            : _misfits.TryGetValue(node, out var slot) ? slot
                : _misfits.TryGetAt((node), out slot) ? slot : null;

    internal void RecordMisfit(AstNode node, BoundType slot)
    {
        _misfits.Set(node, slot);
    }

    internal void ForgetMisfit(AstNode node)
    {
        _misfits.Forget(node);
    }

    private readonly NodeTable<BoundType> _misfits = new();

    private readonly NodeTable<IReadOnlyList<RowSlot>> _rows = new();
    private readonly NodeTable<RowSlot> _rowArguments = new();

    internal IReadOnlyList<RowSlot> RowSlotsOf(VerifyAssertion assertion)
    {
        if (_primary is not null)
        {
            var found = _primary.RowSlotsOf(assertion);
            return found.Count > 0 ? found : (AllowsFallback(assertion) ? _fallback!.RowSlotsOf(assertion) : []);
        }
        return _rows.TryGetValue(assertion, out var slots)
            ? slots
            : _rows.TryGetAt((assertion), out slots) ? slots : [];
    }

    internal IReadOnlyList<RowSlot> WrittenRowSlotsOf(VerifyAssertion assertion)
    {
        var ordered = RowSlotsOf(assertion);
        if (ordered.Count == 0)
            return ordered;
        var written = new Dictionary<(RowSlotKind Kind, string Name), AstNode>();
        foreach (var argument in assertion.Inputs)
        {
            if (RowSlotOf(assertion, argument) is not { } slot)
                continue;
            written[(slot.Kind, slot.Name)] = argument is FieldAssignment named ? named.Value : argument;
        }
        return [.. ordered.Select(slot => written.TryGetValue((slot.Kind, slot.Name), out var input)
            ? slot with { Input = input }
            : slot)];
    }

    internal RowSlot? RowSlotOf(AstNode argument) =>
        _primary is not null
            ? _primary.RowSlotOf(argument) ?? (AllowsFallback(argument) ? _fallback!.RowSlotOf(argument) : null)
            : _rowArguments.TryGetValue(argument, out var slot)
                ? slot
                : _rowArguments.TryGetAt((argument), out slot) ? slot : null;

    internal RowSlot? RowSlotOf(VerifyAssertion assertion, AstNode argument) =>
        RowSlotOf(argument) ?? (argument is FieldAssignment ? null
            : RowSlotsOf(assertion).FirstOrDefault(slot => slot.Input.Location == argument.Location));

    internal void RecordRow(VerifyAssertion assertion, IReadOnlyList<(AstNode Argument, RowSlot Slot)> slots)
    {
        var list = new List<RowSlot>(slots.Count);
        foreach (var (argument, slot) in slots)
        {
            list.Add(slot);
            _rowArguments.Set(argument, slot);
        }
        _rows.Set(assertion, list);
    }

    private readonly NodeTable<(BranchJoin Join, BranchDisagreement? Disagreement)> _joins = new();

    internal BranchJoin? JoinAt(AstNode branch) => JoinEntry(branch)?.Join;

    private (BranchJoin Join, BranchDisagreement? Disagreement)? JoinEntry(AstNode branch) =>
        _primary is not null
            ? _primary.JoinEntry(branch) ?? (AllowsFallback(branch) ? _fallback!.JoinEntry(branch) : null)
            : _joins.TryGetValue(branch, out var entry)
                ? entry
                : _joins.TryGetAt((branch), out entry) ? entry : null;

    internal IReadOnlyList<BranchDisagreement> DisagreementsBelow(AstNode value) =>
        [.. ResultFlow.OutermostBranches(value)
            .Select(branch => JoinEntry(branch) is { } entry ? DisagreementAt(branch, entry.Disagreement) : null)
            .OfType<BranchDisagreement>()];

    internal (BoundType Agreeing, BoundType FirstEvidence)? RefusedInstance(AstNode construct) =>
        _primary is not null
            ? _primary.RefusedInstance(construct) ?? (AllowsFallback(construct) ? _fallback!.RefusedInstance(construct) : null)
            : _refusedInstances.TryGetValue(construct, out var instance) ? instance
                : _refusedInstances.TryGetAt((construct), out instance) ? instance : null;

    internal void RecordRefusedInstance(AstNode construct, BoundType agreeing, BoundType firstEvidence)
    {
        _refusedInstances.Set(construct, (agreeing, firstEvidence));
    }

    internal bool HasNoSlot(AstNode list) =>
        _primary is not null
            ? _primary.HasNoSlot(list) || (AllowsFallback(list) && _fallback!.HasNoSlot(list))
            : _unslottedLists.Contains(SiteKey.Of(list)) && !IsReadMerge(list);

    internal void RecordReadMerge(AstNode value) => _readMerges.Add(SiteKey.Of(value));

    internal bool IsReadMerge(AstNode value) =>
        _primary is not null
            ? _primary.IsReadMerge(value) || (AllowsFallback(value) && _fallback!.IsReadMerge(value))
            : _readMerges.Contains(SiteKey.Of(value));

    private readonly HashSet<SiteKey> _readMerges = new();

    internal void RecordListSlot(AstNode list, bool slotted)
    {
        if (slotted) _unslottedLists.Remove(SiteKey.Of(list));
        else _unslottedLists.Add(SiteKey.Of(list));
    }

    private readonly HashSet<SiteKey> _unslottedLists = new();

    private readonly NodeTable<(BoundType, BoundType)> _refusedInstances = new();

    internal void RecordJoin(AstNode branch, BranchJoin join, BranchDisagreement? disagreement)
    {
        _joins.Set(branch, (join, disagreement));
        _unjudged.Remove(SiteKey.Of(branch));
    }

    internal void RecordJoin(AstNode branch, BranchJoin join, BranchDisagreement? disagreement, BranchDisagreement? unjudged)
    {
        RecordJoin(branch, join, disagreement);
        _unjudged[SiteKey.Of(branch)] = unjudged;
    }

    private readonly Dictionary<SiteKey, BranchDisagreement?> _unjudged = new();

    private BranchDisagreement? DisagreementAt(AstNode branch, BranchDisagreement? judged) =>
        IsReadMerge(branch) && _unjudged.TryGetValue(SiteKey.Of(branch), out var unjudged) ? unjudged : judged;

    internal void ForgetJoin(AstNode branch)
    {
        _joins.Forget(branch);
        _unjudged.Remove(SiteKey.Of(branch));
    }

    internal void RecordSymbol(AstNode node, Symbol symbol)
    {
        _symbols.Set(node, symbol);
    }

    internal Symbol? PathHeadSymbolOf(QualifiedIdentifierExpr path) =>
        _primary is not null
            ? _primary.PathHeadSymbolOf(path) ?? (AllowsFallback(path) ? _fallback!.PathHeadSymbolOf(path) : null)
            : _pathHeadsAt.TryGetValue(SiteKey.Of(path), out var symbol) ? symbol : null;

    internal void RecordPathHead(QualifiedIdentifierExpr path, Symbol head) =>
        _pathHeadsAt[SiteKey.Of(path)] = head;

    internal BoundType? ReceiverOf(AstNode call) =>
        _primary is not null
            ? _primary.ReceiverOf(call) ?? (AllowsFallback(call) ? _fallback!.ReceiverOf(call) : null)
            : _receivers.TryGetValue(call, out var receiver)
                ? receiver
                : _receivers.TryGetAt((call), out receiver) ? receiver : null;

    internal void RecordReceiver(AstNode call, BoundType receiver)
    {
        _receivers.Set(call, receiver);
    }

    private readonly Dictionary<AstNode, Symbol.Declaration> _receiverFunctions = new(ByReference.Instance);

    /// <summary>The function a receiver call applies, with the receiver as its first argument.</summary>
    internal Symbol.Declaration? ReceiverFunctionOf(AstNode call) =>
        _primary is not null
            ? _primary.ReceiverFunctionOf(call) ?? (AllowsFallback(call) ? _fallback!.ReceiverFunctionOf(call) : null)
            : _receiverFunctions.TryGetValue(call, out var function) ? function : null;

    internal void RecordReceiverFunction(AstNode call, Symbol.Declaration function) => _receiverFunctions[call] = function;

    internal BoundType? PathPrefixTypeOf(SourceLocation at, int parts) =>
        _primary is not null
            ? _primary.PathPrefixTypeOf(at, parts) ?? _fallback?.PathPrefixTypeOf(at, parts)
            : _pathPrefixes.TryGetValue((at, parts), out var type) ? type : null;

    internal void RecordPathPrefix(SourceLocation at, int parts, BoundType type) =>
        _pathPrefixes[(at, parts)] = type;

    internal (int Parts, Symbol.Variant Case)? PathPrefixCaseOf(SourceLocation at) =>
        _primary is not null
            ? _primary.PathPrefixCaseOf(at) ?? _fallback?.PathPrefixCaseOf(at)
            : _pathPrefixCases.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixCase(SourceLocation at, int parts, Symbol.Variant variant) =>
        _pathPrefixCases[at] = (parts, variant);

    internal int? CaseMemberLackOf(SourceLocation at) =>
        _primary is not null
            ? _primary.CaseMemberLackOf(at) ?? _fallback?.CaseMemberLackOf(at)
            : _caseMemberLacks.TryGetValue(at, out var member) ? member : null;

    internal void RecordCaseMemberLack(SourceLocation at, int member) =>
        _caseMemberLacks[at] = member;

    internal bool IsRejectionHead(SourceLocation at) =>
        _primary is not null
            ? _primary.IsRejectionHead(at) || (_fallback?.IsRejectionHead(at) ?? false)
            : _rejectionHeads.Contains(at);

    internal void RecordRejectionHead(SourceLocation at) => _rejectionHeads.Add(at);

    internal (int Parts, BoundTypeIdentity.Declared Owner)? PathPrefixRejectionOf(SourceLocation at) =>
        _primary is not null
            ? _primary.PathPrefixRejectionOf(at) ?? _fallback?.PathPrefixRejectionOf(at)
            : _pathPrefixRejections.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixRejection(SourceLocation at, int parts, BoundTypeIdentity.Declared owner) =>
        _pathPrefixRejections[at] = (parts, owner);

    internal void RecordLambdaParameter(LambdaExpr lambda, BoundType? type)
    {
        _lambdaParameters.Set(lambda, type);
    }

    internal void ReportHole(Diagnostic diagnostic, AstNode root, IReadOnlyList<AstNode> causes, bool besideJoins = false,
        AstNode? branchJoin = null) =>
        _holes.Add((diagnostic, root, causes, besideJoins, branchJoin));

    private readonly Dictionary<AstNode, IReadOnlyList<BoundSite>> _scopes = new(ByReference.Instance);

    /// <summary>Keeps the sites of <paramref name="root"/> as the typing walk last saw them, so the scope at a node is
    /// read without walking the root again.</summary>
    internal void RecordScopes(AstNode root, IReadOnlyList<BoundSite> sites) => _scopes[root] = sites;

    /// <summary>The sites the typing walk saw under <paramref name="root"/>; none when it typed no such root.</summary>
    internal IReadOnlyList<BoundSite> ScopesOf(AstNode root) =>
        _primary is not null
            ? _primary._scopes.TryGetValue(root, out var primary) ? primary : _fallback!.ScopesOf(root)
            : _scopes.TryGetValue(root, out var sites) ? sites : [];

    internal void RetractHoles(AstNode root) => _holes.RemoveAll(hole => ReferenceEquals(hole.Root, root));

    private readonly record struct SiteKey(Type Kind, SourceLocation Location, SourceLocation? End, int Segments)
    {
        public static SiteKey Of(AstNode node) => node switch
        {
            MemberAccessExpr { Object: IdentifierExpr { Name: "self", End: null } } =>
                new(typeof(IdentifierExpr), node.Location, node.End, 0),
            QualifiedIdentifierExpr { QualifiesABareName: true } =>
                new(typeof(IdentifierExpr), node.Location, node.End, 0),
            _ => new(node.GetType(), node.Location, node.End, node is QualifiedIdentifierExpr path ? path.Parts.Count : 0),
        };
    }

    private sealed class ByReference : IEqualityComparer<AstNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(AstNode? x, AstNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(AstNode obj) => RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>A fact per node, kept on the node itself and at its place. <see cref="Set"/> and
    /// <see cref="Forget"/> write both; the indexer and <see cref="Remove"/> only the node.</summary>
    private sealed class NodeTable<T> : IEnumerable<KeyValuePair<AstNode, T>>
    {
        private readonly Dictionary<AstNode, T> _byNode = new(ByReference.Instance);
        private readonly Dictionary<SiteKey, T> _bySite = new();

        public T this[AstNode node] { set => _byNode[node] = value; }

        public IEnumerable<T> Values => _byNode.Values;

        public void Set(AstNode node, T value)
        {
            _byNode[node] = value;
            _bySite[SiteKey.Of(node)] = value;
        }

        public void Forget(AstNode node)
        {
            _byNode.Remove(node);
            _bySite.Remove(SiteKey.Of(node));
        }

        public bool Remove(AstNode node) => _byNode.Remove(node);

        public bool TryGetValue(AstNode node, out T value) => _byNode.TryGetValue(node, out value!);

        public bool TryGetAt(AstNode node, out T value) => _bySite.TryGetValue(SiteKey.Of(node), out value!);

        public bool ContainsKey(AstNode node) => _byNode.ContainsKey(node);

        public bool ContainsAt(AstNode node) => _bySite.ContainsKey(SiteKey.Of(node));

        public IEnumerator<KeyValuePair<AstNode, T>> GetEnumerator() => _byNode.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A mark per node, kept on the node itself and at its place.</summary>
    private sealed class NodeSet
    {
        private readonly HashSet<AstNode> _byNode = new(ByReference.Instance);
        private readonly HashSet<SiteKey> _bySite = new();

        public void Include(AstNode node)
        {
            _byNode.Add(node);
            _bySite.Add(SiteKey.Of(node));
        }

        public void Forget(AstNode node)
        {
            _byNode.Remove(node);
            _bySite.Remove(SiteKey.Of(node));
        }

        public bool Contains(AstNode node) => _byNode.Contains(node);

        public bool ContainsAt(AstNode node) => _bySite.Contains(SiteKey.Of(node));
    }
}

