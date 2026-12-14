using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Syntax;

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

    internal BoundFacts(ModuleDecl module) => Module = module;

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
        _holeNodes.TryGetValue(node, out var hole) ? hole : null;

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
        HoleAt(node) ?? (_holeNodes.TryGetAt((node), out var hole) ? hole : null);

    internal bool TryGetFieldOwner(FieldAssignment field, out BoundType? owner)
    {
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
        if (_types.TryGetValue(node, out type)) return true;
        return _types.TryGetAt((node), out type);
    }

    internal BoundType? RecordedTypeOf(AstNode node) =>
        _types.TryGetValue(node, out var type) ? type : null;

    internal BoundType? TypeOf(AstNode node) =>
        TryGetType(node, out var type) ? type : null;

    /// <summary>The type recorded at the place of <paramref name="node"/>, read past the node itself.</summary>
    internal BoundType? TypeAtPlaceOf(AstNode node) =>
        _types.TryGetAt(node, out var type) ? type : null;

    internal Conversion ConversionAt(AstNode node)
    {
        return _conversions.TryGetValue(node, out var conversion)
            ? conversion
            : _conversions.TryGetAt((node), out conversion)
                ? conversion
                : Conversion.None.Instance;
    }

    internal Conversion? RecordedConversionOf(AstNode node) =>
        _conversions.TryGetValue(node, out var conversion) ? conversion : null;

    internal BoundType? SlotAt(AstNode node) =>
        _slots.TryGetValue(node, out var slot)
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
        _conversions.ContainsKey(node) || _conversions.ContainsAt((node));

    internal Symbol? SymbolOf(AstNode name) =>
        _symbols.TryGetValue(name, out var symbol)
              ? symbol
              : _symbols.TryGetAt((name), out symbol) ? symbol : null;

    /// <summary>The symbol recorded at the place of <paramref name="name"/>, read past the node itself.</summary>
    internal Symbol? SymbolAtPlaceOf(AstNode name) =>
        _symbols.TryGetAt(name, out var symbol) ? symbol : null;

    internal IEnumerable<(AstNode Node, Symbol Symbol)> ResolvedNames =>
        _symbols.Select(entry => (entry.Key, entry.Value));

    internal IEnumerable<(ConstructExpr Node, BoundType Type)> TypedConstructions =>
        _types.Where(entry => entry.Key is ConstructExpr && entry.Value is not null)
              .Select(entry => ((ConstructExpr)entry.Key, entry.Value!));

    internal IEnumerable<BoundType> ReferencedTypes =>
        _types.Values.OfType<BoundType>().Concat(_slots.Values)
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
        return _lambdaParameters.TryGetValue(lambda, out type)
            || _lambdaParameters.TryGetAt((lambda), out type);
    }

    internal void RecordLetScope(SourceLocation let, string name, ScopeType? type) => _letScopes[(let, name)] = type;

    internal bool TryGetLetScope(SourceLocation let, string name, out ScopeType? type)
    {
        return _letScopes.TryGetValue((let, name), out type);
    }

    private readonly Dictionary<(SourceLocation, string), ScopeType?> _letScopes = new();

    internal void RecordType(AstNode node, BoundType? type)
    {
        _types.Set(node, type);
    }

    private readonly Dictionary<AstNode, RejectionHandling> _handlings = new(ByReference.Instance);

    /// <summary>Records the rejection handling a <c>match</c> over a rejecting call takes: the form a rewrite marked
    /// on it, or the form its callee's contract gives an unmarked one.</summary>
    internal void RecordHandling(MatchExpr match, RejectionHandling handling) => _handlings[match] = handling;

    internal RejectionHandling? HandlingOf(MatchExpr match) =>
        _handlings.TryGetValue(match, out var handling) ? handling : null;

    private readonly NodeTable<BoundType?> _patternSlots = new();

    internal BoundType? PatternSlotOf(AstNode node) =>
        _patternSlots.TryGetValue(node, out var slot)
              ? slot
              : _patternSlots.TryGetAt((node), out slot) ? slot : null;

    internal bool FollowsARefusedPattern(AstNode binder) =>
        _refusedPatternBinders.Contains(binder);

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
        _scalarPatterns.TryGetValue(pattern, out var meaning)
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
        _usedAtTwoTypes.Contains(value);

    private readonly NodeTable<Symbol.Declaration> _subjectsReadByName = new();

    /// <summary>Records that the row's subject <c>it</c> calling <paramref name="function"/> at <paramref name="subject"/>
    /// is read by the function's name, which a member, binder or parameter in scope there shadows.</summary>
    internal void RecordSubjectReadByName(AstNode subject, Symbol.Declaration function) =>
        _subjectsReadByName.Set(subject, function);

    internal Symbol.Declaration? SubjectReadByName(AstNode subject) =>
        _subjectsReadByName.TryGetValue(subject, out var function)
            ? function
            : _subjectsReadByName.TryGetAt(subject, out function) ? function : null;

    private readonly NodeSet _operands = new();

    internal void RecordOperand(AstNode operand)
    {
        _operands.Include(operand);
    }

    internal bool IsOperand(AstNode node) =>
        _operands.Contains(node) || _operands.ContainsAt((node));

    private readonly NodeSet _ownTypeSeeds = new();

    internal void RecordOwnTypeSeed(AstNode seed)
    {
        _ownTypeSeeds.Include(seed);
    }

    internal bool IsOwnTypeSeed(AstNode node) =>
        _ownTypeSeeds.Contains(node) || _ownTypeSeeds.ContainsAt((node));

    private readonly NodeSet _mappedResults = new();

    internal void RecordMappedResult(AstNode result)
    {
        _mappedResults.Include(result);
    }

    internal bool IsMappedResult(AstNode node) =>
        _mappedResults.Contains(node) || _mappedResults.ContainsAt((node));

    private readonly NodeTable<BoundType> _pins = new();

    internal void RecordPin(LetStatement let, BoundType type)
    {
        _pins.Set(let, type);
        _pinnedValues.Add(let.Value);
    }


    private readonly HashSet<AstNode> _pinnedValues = new(ByReference.Instance);

    internal bool IsPinnedValue(AstNode value) =>
        _pinnedValues.Contains(value);

    internal BoundType? PinOf(LetStatement let) =>
        _pins.TryGetValue(let, out var type) || _pins.TryGetAt((let), out type) ? type : null;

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
        _unwraps.Contains(node) || _unwraps.ContainsAt((node));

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
        _misfits.TryGetValue(node, out var slot) ? slot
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
        _rowArguments.TryGetValue(argument, out var slot)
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
        _joins.TryGetValue(branch, out var entry)
              ? entry
              : _joins.TryGetAt((branch), out entry) ? entry : null;

    internal IReadOnlyList<BranchDisagreement> DisagreementsBelow(AstNode value) =>
        [.. ResultFlow.OutermostBranches(value)
            .Select(branch => JoinEntry(branch) is { } entry ? DisagreementAt(branch, entry.Disagreement) : null)
            .OfType<BranchDisagreement>()];

    internal (BoundType Agreeing, BoundType FirstEvidence)? RefusedInstance(AstNode construct) =>
        _refusedInstances.TryGetValue(construct, out var instance) ? instance
              : _refusedInstances.TryGetAt((construct), out instance) ? instance : null;

    internal void RecordRefusedInstance(AstNode construct, BoundType agreeing, BoundType firstEvidence)
    {
        _refusedInstances.Set(construct, (agreeing, firstEvidence));
    }

    internal bool HasNoSlot(AstNode list) =>
        _unslottedLists.Contains(SiteKey.Of(list)) && !IsReadMerge(list);

    internal void RecordReadMerge(AstNode value) => _readMerges.Add(SiteKey.Of(value));

    internal bool IsReadMerge(AstNode value) =>
        _readMerges.Contains(SiteKey.Of(value));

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
        _pathHeadsAt.TryGetValue(SiteKey.Of(path), out var symbol) ? symbol : null;

    internal void RecordPathHead(QualifiedIdentifierExpr path, Symbol head) =>
        _pathHeadsAt[SiteKey.Of(path)] = head;

    internal BoundType? ReceiverOf(AstNode call) =>
        _receivers.TryGetValue(call, out var receiver)
              ? receiver
              : _receivers.TryGetAt((call), out receiver) ? receiver : null;

    internal void RecordReceiver(AstNode call, BoundType receiver)
    {
        _receivers.Set(call, receiver);
    }

    private readonly Dictionary<AstNode, Symbol.Declaration> _receiverFunctions = new(ByReference.Instance);

    /// <summary>The function a receiver call applies, with the receiver as its first argument.</summary>
    internal Symbol.Declaration? ReceiverFunctionOf(AstNode call) =>
        _receiverFunctions.TryGetValue(call, out var function) ? function : null;

    internal void RecordReceiverFunction(AstNode call, Symbol.Declaration function) => _receiverFunctions[call] = function;

    internal BoundType? PathPrefixTypeOf(SourceLocation at, int parts) =>
        _pathPrefixes.TryGetValue((at, parts), out var type) ? type : null;

    internal void RecordPathPrefix(SourceLocation at, int parts, BoundType type) =>
        _pathPrefixes[(at, parts)] = type;

    internal (int Parts, Symbol.Variant Case)? PathPrefixCaseOf(SourceLocation at) =>
        _pathPrefixCases.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixCase(SourceLocation at, int parts, Symbol.Variant variant) =>
        _pathPrefixCases[at] = (parts, variant);

    internal int? CaseMemberLackOf(SourceLocation at) =>
        _caseMemberLacks.TryGetValue(at, out var member) ? member : null;

    internal void RecordCaseMemberLack(SourceLocation at, int member) =>
        _caseMemberLacks[at] = member;

    internal bool IsRejectionHead(SourceLocation at) =>
        _rejectionHeads.Contains(at);

    internal void RecordRejectionHead(SourceLocation at) => _rejectionHeads.Add(at);

    internal (int Parts, BoundTypeIdentity.Declared Owner)? PathPrefixRejectionOf(SourceLocation at) =>
        _pathPrefixRejections.TryGetValue(at, out var prefix) ? prefix : null;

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
        _scopes.TryGetValue(root, out var sites) ? sites : [];

    private List<BoundFacts>? _secondaryFacts;

    internal IReadOnlyList<BoundFacts> SecondaryFacts => (IReadOnlyList<BoundFacts>?)_secondaryFacts ?? [];

    internal void RetractHoles(AstNode root) => _holes.RemoveAll(hole => ReferenceEquals(hole.Root, root));

    internal void AddSecondaryOverload(BoundFacts other)
    {
        _holes.AddRange(other._holes);
        (_secondaryFacts ??= []).Add(other);
    }

    private readonly record struct SiteKey(Type Kind, SourceLocation Location, SourceLocation? End, int Segments)
    {
        public static SiteKey Of(AstNode node) =>
            new(node.GetType(), node.Location, node.End, node is QualifiedIdentifierExpr path ? path.Parts.Count : 0);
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

