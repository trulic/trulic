using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Hir;

/// <summary>What the binder's typing pass decides at each node of a module: types, conversions, slots, symbols, joins
/// and the holes it leaves. A fact is kept on the canonical <see cref="SyntaxNode"/> the pass typed and, through
/// <see cref="NodeTable{T}"/>, at that node's place.</summary>
internal sealed class BoundFacts
{
    private readonly NodeTable<ImmutableArray<CallInput>> _callInputs = new();
    internal ImmutableArray<CallInput> CallInputs(CallExpressionSyntax call) =>
        _callInputs.TryGetValue(call.Node, out var inputs) ? inputs : [];

    internal void RecordCallInputs(CallExpressionSyntax call, ImmutableArray<CallInput> inputs) =>
        _callInputs[call.Node] = inputs;

    internal List<Diagnostic> CallLabelErrors { get; } = [];

    private readonly NodeTable<BoundType?> _types = new();
    private readonly NodeTable<Conversion> _conversions = new();
    private readonly NodeTable<Symbol> _symbols = new();
    private readonly NodeTable<BoundType> _slots = new();
    private readonly Dictionary<SiteKey, Symbol> _pathHeadsAt = new();
    private readonly NodeTable<ImmutableArray<BoundType?>> _lambdaParameters = new();
    private readonly Dictionary<(SourceLocation At, int Parts), BoundType> _pathPrefixes = new();
    private readonly Dictionary<SourceLocation, (int Parts, Symbol.Variant Case)> _pathPrefixCases = new();
    private readonly Dictionary<SourceLocation, (int Parts, Symbol.Declaration Constant, BoundType? Type)> _pathConstantRoots = new();
    private readonly Dictionary<SourceLocation, int> _caseMemberLacks = new();
    private readonly HashSet<SourceLocation> _rejectionHeads = new();
    private readonly Dictionary<SourceLocation, (int Parts, BoundTypeIdentity.Declared Owner)> _pathPrefixRejections = new();
    private readonly NodeTable<BoundType> _receivers = new();
    private readonly NodeTable<BoundType> _judgedReceivers = new();
    private readonly List<(Diagnostic Diagnostic, SyntaxNode Root, IReadOnlyList<SyntaxNode> Causes, bool BesideJoins, SyntaxNode? BranchJoin)> _holes = [];
    private readonly NodeTable<Hole> _holeNodes = new();
    private readonly Dictionary<SyntaxNode, BoundType?> _fieldOwners = new(ByReference.Instance);

    internal BoundFacts(ParsedModule module) => Module = module;

    internal ParsedModule Module { get; }

    internal IEnumerable<Diagnostic> Diagnostics => _holes.Select(hole => hole.Diagnostic);

    // A constant outside the range has a type all the same, so it hides only an error about the constant itself.
    internal IEnumerable<(Diagnostic Diagnostic, SyntaxNode? BranchJoin)> DiagnosticsBeside(IReadOnlyList<Diagnostic> errors, ModuleAnalysis analysis) =>
        _holes.Where(hole => !errors.Any(error => hole.Causes.Any(cause => Within(error.Location, cause)
                && (error.Code != DiagnosticCodes.IntegerCheckOutOfRange || error.Location == hole.Diagnostic.Location)
                && !(hole.BesideJoins && (IsJoinRefusal(error, cause)
                    || InAnotherResult(error, hole.Diagnostic.Location, cause, errors, analysis))))))
            .Select(hole => (hole.Diagnostic, hole.BranchJoin));

    private bool IsJoinRefusal(Diagnostic error, SyntaxNode within)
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

    private bool InAnotherResult(Diagnostic error, SourceLocation hole, SyntaxNode within, IReadOnlyList<Diagnostic> errors,
        ModuleAnalysis analysis)
    {
        var errorLocation = error.Location;
        IReadOnlyList<SyntaxView>? ResultsOf(SyntaxView view) => view switch
        {
            ListExpressionSyntax { Elements.Count: > 1 } list when SlotAt(list) is null && errors.Any(other =>
                other.Code == DiagnosticCodes.ListLiteralNeedsElementType && other.Location == list.Location) => list.Elements,
            _ when JoinEntry(view.Node) is { } entry && DisagreementAt(view.Node, entry.Disagreement) is { } disagreement
                && errors.Any(other => other.Location == disagreement.Result.Location) => [.. HirTyping.BranchResults(view)],
            _ => null,
        };
        IReadOnlyList<SyntaxView>? Disagreeing(SyntaxView branch)
        {
            if (!ResultFlow.Branches(branch)) return null;
            var inner = HirTyping.BranchResults(branch).ToList();
            var joined = HirTyping.JoinTypes(inner, TypeOf, this, analysis);
            var types = inner.Select(result => joined is not null && joined.TryGetValue(result, out var type) ? type : TypeOf(result)).ToList();
            return types is [{ } first, _, ..] && types.All(type => type is not null)
                && types.Any(type => !ModuleAnalysis.SameType(type!, first)) ? inner : null;
        }
        if (SyntaxView.Of(within) is { } withinView)
        {
            for (var results = ResultsOf(withinView); results is not null
                 && results.FirstOrDefault(result => Within(errorLocation, result.Node)) is { } errorIn
                 && results.FirstOrDefault(result => Within(hole, result.Node)) is { } holeIn;)
            {
                if (!ReferenceEquals(errorIn.Node, holeIn.Node))
                    return true;
                results = Disagreeing(holeIn);
            }
            return Within(errorLocation, within) && Within(hole, within)
                && SyntaxWalk.Children(withinView).Any(child => InAnotherResult(error, hole, child.Node, errors, analysis));
        }
        return false;
    }

    private bool MixedListAt(SyntaxNode node, SourceLocation at)
    {
        if (SyntaxView.Of(node) is not { } view)
            return false;
        return view is ListExpressionSyntax { Elements.Count: > 1 } list && list.Location == at && SlotAt(list) is null
            || Within(at, node) && SyntaxWalk.Children(view).Any(child => MixedListAt(child.Node, at));
    }

    private HashSet<(SourceLocation, string)>? _joinRefusals;

    internal sealed record Hole(bool Cascade, IReadOnlyList<SyntaxNode> Causes);

    internal Hole? HoleAt(SyntaxNode node) =>
        _holeNodes.TryGetValue(node, out var hole) ? hole : null;

    internal Hole? HoleAt(SyntaxView view) => HoleAt(view.Node);

    internal LetStatementSyntax? LetReadBy(SyntaxNode node) =>
        (SymbolOf(node) as Symbol.Let
            ?? (SyntaxView.Of(node) is QualifiedNameExpressionSyntax path ? PathHeadSymbolOf(path) as Symbol.Let : null))?.Statement;

    internal LetStatementSyntax? LetReadBy(SyntaxView view) => LetReadBy(view.Node);

    internal bool HasSiblingRefusalBelow(SyntaxNode node, ModuleAnalysis analysis) =>
        HasSiblingRefusalBelow(node, analysis, new HashSet<SyntaxNode>(ByReference.Instance));

    internal bool HasSiblingRefusalBelow(SyntaxView view, ModuleAnalysis analysis) =>
        HasSiblingRefusalBelow(view.Node, analysis);

    private bool HasSiblingRefusalBelow(SyntaxNode node, ModuleAnalysis analysis, HashSet<SyntaxNode> seen)
    {
        if (!seen.Add(node)) return false;
        var binding = LetReadBy(node);
        return JoinAt(node)?.RefusedSiblings == true
            || HoleAt(node) is not null && TypeOf(node) is { } source
                && (MisfitSlotAt(node) ?? SlotAt(node)) is { } slot
                && ConversionLattice.Siblings(source, slot, analysis) is not null
            || binding is { Value: { } value } && HasSiblingRefusalBelow(value.Node, analysis, seen)
            || SyntaxView.Of(node) is { } view
                && SyntaxWalk.EvaluatedChildren(view).Any(child => HasSiblingRefusalBelow(child.Node, analysis, seen));
    }

    internal bool HasChildSiblingRefusal(SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view
        && SyntaxWalk.EvaluatedChildren(view).Any(child => HasSiblingRefusalBelow(child.Node, analysis));

    internal bool HasChildSiblingRefusal(SyntaxView view, ModuleAnalysis analysis) =>
        HasChildSiblingRefusal(view.Node, analysis);

    internal void RecordHole(SyntaxNode node, Hole hole) => _holeNodes.Set(node, hole);

    internal void RecordHole(SyntaxView view, Hole hole) => RecordHole(view.Node, hole);

    internal Hole? HoleAtPlace(SyntaxNode node) =>
        HoleAt(node) ?? (_holeNodes.TryGetAt(node, out var hole) ? hole : null);

    internal Hole? HoleAtPlace(SyntaxView view) => HoleAtPlace(view.Node);

    internal bool TryGetFieldOwner(SyntaxNode field, out BoundType? owner) =>
        _fieldOwners.TryGetValue(field, out owner);

    internal bool TryGetFieldOwner(FieldAssignmentSyntax field, out BoundType? owner) =>
        _fieldOwners.TryGetValue(field.Node, out owner);

    internal void RecordFieldOwner(SyntaxNode field, BoundType? owner) => _fieldOwners[field] = owner;

    internal void RecordFieldOwner(FieldAssignmentSyntax field, BoundType? owner) => _fieldOwners[field.Node] = owner;

    private static bool Within(SourceLocation at, SyntaxNode root)
    {
        var view = SyntaxView.Of(root);
        var start = view?.Location ?? root.Location;
        var end = view?.End ?? root.EndLocation;
        return Compare(at, start) >= 0 && Compare(at, end) <= 0;
    }

    private static int Compare(SourceLocation a, SourceLocation b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

    internal bool TryGetType(SyntaxNode node, out BoundType? type)
    {
        if (_types.TryGetValue(node, out type)) return true;
        return _types.TryGetAt(node, out type);
    }

    internal bool TryGetType(SyntaxView view, out BoundType? type) => TryGetType(view.Node, out type);

    internal BoundType? RecordedTypeOf(SyntaxNode node) =>
        _types.TryGetValue(node, out var type) ? type : null;

    internal BoundType? RecordedTypeOf(SyntaxView view) => RecordedTypeOf(view.Node);

    internal BoundType? TypeOf(SyntaxNode node) =>
        TryGetType(node, out var type) ? type : null;

    internal BoundType? TypeOf(SyntaxView view) => TypeOf(view.Node);

    /// <summary>The type recorded at the place of <paramref name="node"/>, read past the node itself.</summary>
    internal BoundType? TypeAtPlaceOf(SyntaxNode node) =>
        _types.TryGetAt(node, out var type) ? type : null;

    internal BoundType? TypeAtPlaceOf(SyntaxView view) => TypeAtPlaceOf(view.Node);

    internal Conversion ConversionAt(SyntaxNode node) =>
        _conversions.TryGetValue(node, out var conversion)
            ? conversion
            : _conversions.TryGetAt(node, out conversion)
                ? conversion
                : Conversion.None.Instance;

    internal Conversion ConversionAt(SyntaxView view) => ConversionAt(view.Node);

    internal Conversion? RecordedConversionOf(SyntaxNode node) =>
        _conversions.TryGetValue(node, out var conversion) ? conversion : null;

    internal Conversion? RecordedConversionOf(SyntaxView view) => RecordedConversionOf(view.Node);

    internal BoundType? SlotAt(SyntaxNode node) =>
        _slots.TryGetValue(node, out var slot)
            ? slot
            : _slots.TryGetAt(node, out slot) ? slot : null;

    internal BoundType? SlotAt(SyntaxView view) => SlotAt(view.Node);

    internal BoundType? ComparisonSlotAt(SyntaxNode node) => SlotAt(node) ?? MisfitSlotAt(node);

    internal BoundType? ComparisonSlotAt(SyntaxView view) => ComparisonSlotAt(view.Node);

    internal Conversion? ConversionChecked(SyntaxNode node, BoundType source, BoundType target) =>
        SlotAt(node) is { } slot && ModuleAnalysis.SameType(slot, target)
        && TypeOf(node) is { } type && ModuleAnalysis.SameType(type, source)
            ? ConversionAt(node)
            : null;

    internal Conversion? ConversionChecked(SyntaxView view, BoundType source, BoundType target) =>
        ConversionChecked(view.Node, source, target);

    internal sealed record ResultAt(SyntaxView Node, BoundType? Type, BoundType Slot);

    internal IReadOnlyList<ResultAt> ResultsAt(
        SyntaxView value, BoundType slot, ModuleAnalysis analysis, bool expandListBuilders = false)
    {
        var results = new List<ResultAt>();
        Gather(value, slot);
        return results;

        void Gather(SyntaxView part, BoundType partSlot)
        {
            if (ResultFlow.Branches(part))
            {
                foreach (var leaf in ResultFlow.Leaves(part))
                    Gather(leaf, partSlot);
                return;
            }
            var node = part is ExpressionStatementSyntax { Expression: { } expression } ? expression : part;
            var expandList = expandListBuilders
                && partSlot.Identity is BoundTypeIdentity.BuiltIn { Name: "List" }
                && ListBuilders.Builds(node);
            if ((expandList || ResultFlow.BranchesBelow(node)) && analysis.ResolveBaseType(partSlot)?.Base is
                    { Identity: BoundTypeIdentity.BuiltIn { Name: var container }, TypeArguments: [var argument] })
            {
                if (container == "Option" && node is SomeExpressionSyntax { Value: { } someValue })
                {
                    Gather(someValue, argument);
                    return;
                }
                if (container == "List" && ListBuilders.Builds(node))
                {
                    if (node is ListExpressionSyntax literal)
                        foreach (var item in literal.Elements)
                            Gather(item, argument);
                    else if (ListBuilders.AddedTo(node) is var (receiver, added))
                    {
                        Gather(receiver, partSlot);
                        Gather(added, argument);
                    }
                    else if (node is CallExpressionSyntax { Arguments: [var repeated, _] })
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

    internal IReadOnlyList<ResultAt> ResultsAt(
        SyntaxNode value, BoundType slot, ModuleAnalysis analysis, bool expandListBuilders = false) =>
        SyntaxView.Of(value) is { } view ? ResultsAt(view, slot, analysis, expandListBuilders) : [];

    internal bool HasConversionEntry(SyntaxNode node) =>
        _conversions.ContainsKey(node) || _conversions.ContainsAt(node);

    internal bool HasConversionEntry(SyntaxView view) => HasConversionEntry(view.Node);

    internal Symbol? SymbolOf(SyntaxNode name) =>
        _symbols.TryGetValue(name, out var symbol)
            ? symbol
            : _symbols.TryGetAt(name, out symbol) ? symbol : null;

    internal Symbol? SymbolOf(SyntaxView view) => SymbolOf(view.Node);

    /// <summary>The symbol recorded at the place of <paramref name="name"/>, read past the node itself.</summary>
    internal Symbol? SymbolAtPlaceOf(SyntaxNode name) =>
        _symbols.TryGetAt(name, out var symbol) ? symbol : null;

    internal Symbol? SymbolAtPlaceOf(SyntaxView view) => SymbolAtPlaceOf(view.Node);

    internal IEnumerable<(SyntaxNode Node, Symbol Symbol)> ResolvedNames =>
        _symbols.Select(entry => (entry.Key, entry.Value));

    internal IEnumerable<(ConstructExpressionSyntax Node, BoundType Type)> TypedConstructions =>
        _types.Where(entry => entry.Value is not null && SyntaxView.Of(entry.Key) is ConstructExpressionSyntax)
              .Select(entry => ((ConstructExpressionSyntax)SyntaxView.Of(entry.Key)!, entry.Value!));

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

    /// <summary>The type of the parameter at <paramref name="index"/> of <paramref name="lambda"/>.</summary>
    internal bool TryGetLambdaParameter(LambdaExpressionSyntax lambda, int index, out BoundType? type) =>
        TryGetLambdaParameter(lambda.Node, index, out type);

    internal bool TryGetLambdaParameter(SyntaxNode lambda, int index, out BoundType? type)
    {
        type = null;
        if (!_lambdaParameters.TryGetValue(lambda, out var types) && !_lambdaParameters.TryGetAt(lambda, out types))
            return false;
        if (types.IsDefault || index >= types.Length)
            return false;
        type = types[index];
        return true;
    }

    internal void RecordLetScope(SourceLocation let, string name, ScopeType? type) => _letScopes[(let, name)] = type;

    internal bool TryGetLetScope(SourceLocation let, string name, out ScopeType? type) =>
        _letScopes.TryGetValue((let, name), out type);

    private readonly Dictionary<(SourceLocation, string), ScopeType?> _letScopes = new();

    internal void RecordType(SyntaxNode node, BoundType? type) => _types.Set(node, type);

    internal void RecordType(SyntaxView view, BoundType? type) => _types.Set(view.Node, type);

    private readonly Dictionary<SyntaxNode, RejectionHandling> _handlings = new(ByReference.Instance);

    private readonly NodeTable<StructuralFold> _folds = new();
    internal void RecordFold(MatchExpressionSyntax match, StructuralFold fold) => _folds[match.Node] = fold;
    internal StructuralFold? FoldOf(MatchExpressionSyntax match) => _folds.TryGetValue(match.Node, out var fold) ? fold : null;

    /// <summary>Records the rejection handling a <c>match</c> over a rejecting call takes: the form a rewrite marked
    /// on it, or the form its callee's contract gives an unmarked one.</summary>
    internal void RecordHandling(MatchExpressionSyntax match, RejectionHandling handling) => _handlings[match.Node] = handling;

    internal RejectionHandling? HandlingOf(MatchExpressionSyntax match) =>
        _handlings.TryGetValue(match.Node, out var handling) ? handling : null;

    internal RejectionHandling? HandlingOf(SyntaxNode match) =>
        _handlings.TryGetValue(match, out var handling) ? handling : null;

    private readonly NodeTable<BoundType?> _patternSlots = new();

    internal BoundType? PatternSlotOf(SyntaxNode node) =>
        _patternSlots.TryGetValue(node, out var slot)
            ? slot
            : _patternSlots.TryGetAt(node, out slot) ? slot : null;

    internal BoundType? PatternSlotOf(SyntaxView view) => PatternSlotOf(view.Node);

    internal bool FollowsARefusedPattern(SyntaxNode binder) => _refusedPatternBinders.Contains(binder);

    internal bool FollowsARefusedPattern(SyntaxView binder) => _refusedPatternBinders.Contains(binder.Node);

    internal void RecordRefusedPatternBinder(SyntaxNode binder) => _refusedPatternBinders.Add(binder);

    internal void RecordRefusedPatternBinder(SyntaxView binder) => _refusedPatternBinders.Add(binder.Node);

    private readonly HashSet<SyntaxNode> _refusedPatternBinders = new(ByReference.Instance);

    /// <summary>The binding in scope that a <c>let</c> binds the name of again: an earlier <c>let</c>, a parameter, or
    /// a pattern, lambda or <c>forall</c> binder.</summary>
    internal Symbol? RebindingOf(SyntaxNode let) => _rebindings.TryGetValue(let, out var prior) ? prior : null;

    internal void RecordRebinding(SyntaxNode let, Symbol prior) => _rebindings[let] = prior;

    private readonly Dictionary<SyntaxNode, Symbol> _rebindings = new(ByReference.Instance);

    /// <summary>The pattern binders behind a read that an arrow's root types as a parameter: a fact head's binder,
    /// or each source's binder of a source list.</summary>
    internal IReadOnlyList<SyntaxNode> RootBindersOf(SyntaxNode read) =>
        _rootBinderReads.TryGetValue(read, out var binders) ? binders : [];

    internal void RecordRootBinderRead(SyntaxNode read, IReadOnlyList<SyntaxNode> binders) => _rootBinderReads[read] = binders;

    private readonly Dictionary<SyntaxNode, IReadOnlyList<SyntaxNode>> _rootBinderReads = new(ByReference.Instance);

    internal void RecordPatternSlot(SyntaxNode node, BoundType? slot) => _patternSlots.Set(node, slot);

    internal void RecordPatternSlot(SyntaxView view, BoundType? slot) => _patternSlots.Set(view.Node, slot);

    internal sealed record ScalarPatternMeaning(
        BoundType Scalar,
        BoundType Position,
        IReadOnlyList<BoundType> AliasPath);

    private readonly NodeTable<ScalarPatternMeaning> _scalarPatterns = new();

    internal ScalarPatternMeaning? ScalarPatternOf(SyntaxNode pattern) =>
        _scalarPatterns.TryGetValue(pattern, out var meaning)
            ? meaning
            : _scalarPatterns.TryGetAt(pattern, out meaning) ? meaning : null;

    internal ScalarPatternMeaning? ScalarPatternOf(SyntaxView pattern) => ScalarPatternOf(pattern.Node);

    internal void RecordScalarPattern(SyntaxNode pattern, ScalarPatternMeaning meaning) => _scalarPatterns.Set(pattern, meaning);

    internal void RecordScalarPattern(SyntaxView pattern, ScalarPatternMeaning meaning) => _scalarPatterns.Set(pattern.Node, meaning);

    internal void RecordTransient(SyntaxNode node, BoundType type) => _types[node] = type;

    internal void RecordTransient(SyntaxView view, BoundType type) => _types[view.Node] = type;

    private readonly HashSet<SyntaxNode> _usedAtTwoTypes = new(ByReference.Instance);

    internal void RecordUsedAtTwoTypes(SyntaxNode value) => _usedAtTwoTypes.Add(value);

    internal void RecordUsedAtTwoTypes(SyntaxView value) => _usedAtTwoTypes.Add(value.Node);

    internal bool UsedAtTwoTypes(SyntaxNode value) => _usedAtTwoTypes.Contains(value);

    internal bool UsedAtTwoTypes(SyntaxView value) => _usedAtTwoTypes.Contains(value.Node);

    private readonly NodeTable<Symbol.Declaration> _subjectsReadByName = new();

    /// <summary>Records that the row's subject <c>it</c> calling <paramref name="function"/> at <paramref name="subject"/>
    /// is read by the function's name, which a member, binder or parameter in scope there shadows.</summary>
    internal void RecordSubjectReadByName(SyntaxNode subject, Symbol.Declaration function) =>
        _subjectsReadByName.Set(subject, function);

    internal void RecordSubjectReadByName(SyntaxView subject, Symbol.Declaration function) =>
        _subjectsReadByName.Set(subject.Node, function);

    internal Symbol.Declaration? SubjectReadByName(SyntaxNode subject) =>
        _subjectsReadByName.TryGetValue(subject, out var function)
            ? function
            : _subjectsReadByName.TryGetAt(subject, out function) ? function : null;

    internal Symbol.Declaration? SubjectReadByName(SyntaxView subject) => SubjectReadByName(subject.Node);

    private readonly NodeSet _operands = new();

    internal void RecordOperand(SyntaxNode operand) => _operands.Include(operand);

    internal void RecordOperand(SyntaxView operand) => _operands.Include(operand.Node);

    internal bool IsOperand(SyntaxNode node) => _operands.Contains(node) || _operands.ContainsAt(node);

    internal bool IsOperand(SyntaxView view) => IsOperand(view.Node);

    private readonly NodeSet _ownTypeSeeds = new();

    internal void RecordOwnTypeSeed(SyntaxNode seed) => _ownTypeSeeds.Include(seed);

    internal void RecordOwnTypeSeed(SyntaxView seed) => _ownTypeSeeds.Include(seed.Node);

    internal bool IsOwnTypeSeed(SyntaxNode node) => _ownTypeSeeds.Contains(node) || _ownTypeSeeds.ContainsAt(node);

    internal bool IsOwnTypeSeed(SyntaxView view) => IsOwnTypeSeed(view.Node);

    private readonly NodeSet _mappedResults = new();

    internal void RecordMappedResult(SyntaxNode result) => _mappedResults.Include(result);

    internal void RecordMappedResult(SyntaxView result) => _mappedResults.Include(result.Node);

    internal bool IsMappedResult(SyntaxNode node) => _mappedResults.Contains(node) || _mappedResults.ContainsAt(node);

    internal bool IsMappedResult(SyntaxView view) => IsMappedResult(view.Node);

    private readonly NodeTable<BoundType> _pins = new();

    internal void RecordPin(LetStatementSyntax let, BoundType type)
    {
        _pins.Set(let.Node, type);
        if (let.Value is { } value)
            _pinnedValues.Add(value.Node);
    }

    private readonly HashSet<SyntaxNode> _pinnedValues = new(ByReference.Instance);

    internal bool IsPinnedValue(SyntaxNode value) => _pinnedValues.Contains(value);

    internal bool IsPinnedValue(SyntaxView value) => _pinnedValues.Contains(value.Node);

    internal BoundType? PinOf(LetStatementSyntax let) =>
        _pins.TryGetValue(let.Node, out var type) || _pins.TryGetAt(let.Node, out type) ? type : null;

    internal BoundType? PinOf(SyntaxNode let) =>
        _pins.TryGetValue(let, out var type) || _pins.TryGetAt(let, out type) ? type : null;

    internal void ForgetTransient(SyntaxNode node) => _types.Remove(node);

    internal void ForgetTransient(SyntaxView view) => _types.Remove(view.Node);

    internal void ForgetRound(SyntaxNode node)
    {
        _types.Forget(node);
        _unslottedLists.Remove(SiteKey.Of(node));
        ForgetJoin(node);
        _readMerges.Remove(SiteKey.Of(node));
        _usedAtTwoTypes.Remove(node);
        _refusedPatternBinders.Remove(node);
        _rebindings.Remove(node);
        if (SyntaxView.Of(node) is not LetStatementSyntax let) return;
        _pins.Forget(let.Node);
        if (let.Value is { } value)
            _pinnedValues.Remove(value.Node);
    }

    internal void ForgetRound(SyntaxView view) => ForgetRound(view.Node);

    private readonly NodeSet _unwraps = new();

    internal bool Unwraps(SyntaxNode node) => _unwraps.Contains(node) || _unwraps.ContainsAt(node);

    internal bool Unwraps(SyntaxView view) => Unwraps(view.Node);

    internal void RecordUnwrap(SyntaxNode node, bool unwraps)
    {
        if (unwraps)
            _unwraps.Include(node);
        else
            _unwraps.Forget(node);
    }

    internal void RecordUnwrap(SyntaxView view, bool unwraps) => RecordUnwrap(view.Node, unwraps);

    internal void RecordConversion(SyntaxNode node, Conversion conversion, BoundType? slot = null)
    {
        _conversions.Set(node, conversion);
        if (slot is null)
        {
            _slots.Forget(node);
            return;
        }
        _slots.Set(node, slot);
        // An earlier walk can have judged the value at another slot.
        _misfits.Forget(node);
    }

    internal void RecordConversion(SyntaxView view, Conversion conversion, BoundType? slot = null) =>
        RecordConversion(view.Node, conversion, slot);

    internal BoundType? MisfitSlotAt(SyntaxNode node) =>
        _misfits.TryGetValue(node, out var slot) ? slot
            : _misfits.TryGetAt(node, out slot) ? slot : null;

    internal BoundType? MisfitSlotAt(SyntaxView view) => MisfitSlotAt(view.Node);

    internal void RecordMisfit(SyntaxNode node, BoundType slot) => _misfits.Set(node, slot);

    internal void RecordMisfit(SyntaxView view, BoundType slot) => _misfits.Set(view.Node, slot);

    internal void ForgetMisfit(SyntaxNode node) => _misfits.Forget(node);

    internal void ForgetMisfit(SyntaxView view) => _misfits.Forget(view.Node);

    private readonly NodeTable<BoundType> _misfits = new();

    /// <summary>Each value that does not convert to its slot, with the slot.</summary>
    internal IEnumerable<KeyValuePair<SyntaxNode, BoundType>> Misfits => _misfits;

    private readonly NodeTable<IReadOnlyList<RowSlot>> _rows = new();
    private readonly NodeTable<RowSlot> _rowArguments = new();

    internal IReadOnlyList<RowSlot> RowSlotsOf(VerifyRowSyntax row) => RowSlotsOf(row.Node);

    internal IReadOnlyList<RowSlot> RowSlotsOf(SyntaxNode row) =>
        _rows.TryGetValue(row, out var slots)
            ? slots
            : _rows.TryGetAt(row, out slots) ? slots : [];

    internal IReadOnlyList<RowSlot> WrittenRowSlotsOf(VerifyRowSyntax row)
    {
        var ordered = RowSlotsOf(row);
        if (ordered.Count == 0)
            return ordered;
        var written = new Dictionary<(RowSlotKind Kind, string Name), SyntaxView>();
        foreach (var argument in row.Inputs)
        {
            if (RowSlotOf(row, argument) is not { } slot)
                continue;
            if (argument is FieldAssignmentSyntax { Value: { } val })
                written[(slot.Kind, slot.Name)] = val;
            else
                written[(slot.Kind, slot.Name)] = argument;
        }
        return [.. ordered.Select(slot => written.TryGetValue((slot.Kind, slot.Name), out var input)
            ? slot with { Input = input }
            : slot)];
    }

    internal RowSlot? RowSlotOf(SyntaxNode argument) =>
        _rowArguments.TryGetValue(argument, out var slot)
            ? slot
            : _rowArguments.TryGetAt(argument, out slot) ? slot : null;

    internal RowSlot? RowSlotOf(SyntaxView argument) => RowSlotOf(argument.Node);

    internal RowSlot? RowSlotOf(VerifyRowSyntax row, SyntaxView argument) =>
        RowSlotOf(argument) ?? (argument is FieldAssignmentSyntax ? null
            : RowSlotsOf(row).FirstOrDefault(slot => slot.Input.Location == argument.Location));

    internal void RecordRow(VerifyRowSyntax row, IReadOnlyList<(SyntaxView Argument, RowSlot Slot)> slots)
    {
        var list = new List<RowSlot>(slots.Count);
        foreach (var (argument, slot) in slots)
        {
            list.Add(slot);
            _rowArguments.Set(argument.Node, slot);
        }
        _rows.Set(row.Node, list);
    }

    private readonly NodeTable<(BranchJoin Join, BranchDisagreement? Disagreement)> _joins = new();

    internal BranchJoin? JoinAt(SyntaxNode branch) => JoinEntry(branch)?.Join;

    internal BranchJoin? JoinAt(SyntaxView branch) => JoinAt(branch.Node);

    private (BranchJoin Join, BranchDisagreement? Disagreement)? JoinEntry(SyntaxNode branch) =>
        _joins.TryGetValue(branch, out var entry)
            ? entry
            : _joins.TryGetAt(branch, out entry) ? entry : null;

    internal IReadOnlyList<BranchDisagreement> DisagreementsBelow(SyntaxView value) =>
        [.. ResultFlow.OutermostBranches(value)
            .Select(branch => JoinEntry(branch.Node) is { } entry ? DisagreementAt(branch.Node, entry.Disagreement) : null)
            .OfType<BranchDisagreement>()];

    internal IReadOnlyList<BranchDisagreement> DisagreementsBelow(SyntaxNode value) =>
        SyntaxView.Of(value) is { } view ? DisagreementsBelow(view) : [];

    internal (BoundType Agreeing, BoundType FirstEvidence)? RefusedInstance(SyntaxNode construct) =>
        _refusedInstances.TryGetValue(construct, out var instance) ? instance
            : _refusedInstances.TryGetAt(construct, out instance) ? instance : null;

    internal (BoundType Agreeing, BoundType FirstEvidence)? RefusedInstance(SyntaxView construct) =>
        RefusedInstance(construct.Node);

    internal void RecordRefusedInstance(SyntaxNode construct, BoundType agreeing, BoundType firstEvidence) =>
        _refusedInstances.Set(construct, (agreeing, firstEvidence));

    internal void RecordRefusedInstance(SyntaxView construct, BoundType agreeing, BoundType firstEvidence) =>
        _refusedInstances.Set(construct.Node, (agreeing, firstEvidence));

    internal bool HasNoSlot(SyntaxNode list) =>
        _unslottedLists.Contains(SiteKey.Of(list)) && !IsReadMerge(list);

    internal bool HasNoSlot(SyntaxView list) => HasNoSlot(list.Node);

    internal void RecordReadMerge(SyntaxNode value) => _readMerges.Add(SiteKey.Of(value));

    internal void RecordReadMerge(SyntaxView value) => RecordReadMerge(value.Node);

    internal bool IsReadMerge(SyntaxNode value) => _readMerges.Contains(SiteKey.Of(value));

    internal bool IsReadMerge(SyntaxView value) => IsReadMerge(value.Node);

    private readonly HashSet<SiteKey> _readMerges = new();

    internal void RecordListSlot(SyntaxNode list, bool slotted)
    {
        if (slotted) _unslottedLists.Remove(SiteKey.Of(list));
        else _unslottedLists.Add(SiteKey.Of(list));
    }

    internal void RecordListSlot(SyntaxView list, bool slotted) => RecordListSlot(list.Node, slotted);

    private readonly HashSet<SiteKey> _unslottedLists = new();

    private readonly NodeTable<(BoundType, BoundType)> _refusedInstances = new();

    internal void RecordJoin(SyntaxNode branch, BranchJoin join, BranchDisagreement? disagreement)
    {
        _joins.Set(branch, (join, disagreement));
        _unjudged.Remove(SiteKey.Of(branch));
    }

    internal void RecordJoin(SyntaxView branch, BranchJoin join, BranchDisagreement? disagreement) =>
        RecordJoin(branch.Node, join, disagreement);

    internal void RecordJoin(SyntaxNode branch, BranchJoin join, BranchDisagreement? disagreement, BranchDisagreement? unjudged)
    {
        RecordJoin(branch, join, disagreement);
        _unjudged[SiteKey.Of(branch)] = unjudged;
    }

    internal void RecordJoin(SyntaxView branch, BranchJoin join, BranchDisagreement? disagreement, BranchDisagreement? unjudged) =>
        RecordJoin(branch.Node, join, disagreement, unjudged);

    private readonly Dictionary<SiteKey, BranchDisagreement?> _unjudged = new();

    private BranchDisagreement? DisagreementAt(SyntaxNode branch, BranchDisagreement? judged) =>
        IsReadMerge(branch) && _unjudged.TryGetValue(SiteKey.Of(branch), out var unjudged) ? unjudged : judged;

    internal void ForgetJoin(SyntaxNode branch)
    {
        _joins.Forget(branch);
        _unjudged.Remove(SiteKey.Of(branch));
    }

    internal void ForgetJoin(SyntaxView branch) => ForgetJoin(branch.Node);

    internal void RecordSymbol(SyntaxNode node, Symbol symbol) => _symbols.Set(node, symbol);

    internal void RecordSymbol(SyntaxView view, Symbol symbol) => _symbols.Set(view.Node, symbol);

    internal Symbol? PathHeadSymbolOf(QualifiedNameExpressionSyntax path) =>
        _pathHeadsAt.TryGetValue(SiteKey.Of(path.Node), out var symbol) ? symbol : null;

    internal Symbol? PathHeadSymbolOf(SyntaxNode path) =>
        _pathHeadsAt.TryGetValue(SiteKey.Of(path), out var symbol) ? symbol : null;

    internal void RecordPathHead(QualifiedNameExpressionSyntax path, Symbol head) =>
        _pathHeadsAt[SiteKey.Of(path.Node)] = head;

    internal void RecordPathHead(SyntaxNode path, Symbol head) =>
        _pathHeadsAt[SiteKey.Of(path)] = head;

    internal BoundType? ReceiverOf(SyntaxNode call) =>
        _receivers.TryGetValue(call, out var receiver)
            ? receiver
            : _receivers.TryGetAt(call, out receiver) ? receiver : null;

    internal BoundType? ReceiverOf(SyntaxView call) => ReceiverOf(call.Node);

    internal void RecordReceiver(SyntaxNode call, BoundType receiver) => _receivers.Set(call, receiver);

    internal void RecordReceiver(SyntaxView call, BoundType receiver) => _receivers.Set(call.Node, receiver);

    /// <summary>The own type of a written list, when a peer gives the slot that the <c>add</c> builds. The list is built at
    /// the slot, but the item is judged against this type: a slot that a peer gives is no target for sibling aliases.</summary>
    internal BoundType? JudgedReceiverOf(SyntaxNode call) =>
        _judgedReceivers.TryGetValue(call, out var receiver)
            ? receiver
            : _judgedReceivers.TryGetAt(call, out receiver) ? receiver : null;

    internal void RecordJudgedReceiver(SyntaxView call, BoundType? receiver)
    {
        if (receiver is null) _judgedReceivers.Forget(call.Node);
        else _judgedReceivers.Set(call.Node, receiver);
    }

    private readonly Dictionary<SyntaxNode, Symbol.Declaration> _receiverFunctions = new(ByReference.Instance);

    /// <summary>The function a receiver call applies, with the receiver as its first argument.</summary>
    internal Symbol.Declaration? ReceiverFunctionOf(SyntaxNode call) =>
        _receiverFunctions.TryGetValue(call, out var function) ? function : null;

    internal Symbol.Declaration? ReceiverFunctionOf(SyntaxView call) => ReceiverFunctionOf(call.Node);

    internal void RecordReceiverFunction(SyntaxNode call, Symbol.Declaration function) => _receiverFunctions[call] = function;

    internal void RecordReceiverFunction(SyntaxView call, Symbol.Declaration function) => _receiverFunctions[call.Node] = function;

    internal BoundType? PathPrefixTypeOf(SourceLocation at, int parts) =>
        _pathPrefixes.TryGetValue((at, parts), out var type) ? type : null;

    internal void RecordPathPrefix(SourceLocation at, int parts, BoundType type) =>
        _pathPrefixes[(at, parts)] = type;

    internal (int Parts, Symbol.Variant Case)? PathPrefixCaseOf(SourceLocation at) =>
        _pathPrefixCases.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixCase(SourceLocation at, int parts, Symbol.Variant variant) =>
        _pathPrefixCases[at] = (parts, variant);

    /// <summary>The module constant the first parts of a dotted name read, such as <c>Limits</c> in
    /// <c>Limits.Upper</c> or <c>L.Limits</c> in <c>L.Limits.Upper</c>, when the rest reads its members.</summary>
    internal (int Parts, Symbol.Declaration Constant, BoundType? Type)? PathConstantRootOf(SourceLocation at) =>
        _pathConstantRoots.TryGetValue(at, out var root) ? root : null;

    internal void RecordPathConstantRoot(SourceLocation at, (int Parts, Symbol.Declaration Constant, BoundType? Type) root) =>
        _pathConstantRoots[at] = root;

    internal int? CaseMemberLackOf(SourceLocation at) =>
        _caseMemberLacks.TryGetValue(at, out var member) ? member : null;

    internal void RecordCaseMemberLack(SourceLocation at, int member) =>
        _caseMemberLacks[at] = member;

    internal bool IsRejectionHead(SourceLocation at) => _rejectionHeads.Contains(at);

    internal void RecordRejectionHead(SourceLocation at) => _rejectionHeads.Add(at);

    internal (int Parts, BoundTypeIdentity.Declared Owner)? PathPrefixRejectionOf(SourceLocation at) =>
        _pathPrefixRejections.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixRejection(SourceLocation at, int parts, BoundTypeIdentity.Declared owner) =>
        _pathPrefixRejections[at] = (parts, owner);

    internal void RecordLambdaParameters(LambdaExpressionSyntax lambda, ImmutableArray<BoundType?> types) =>
        _lambdaParameters.Set(lambda.Node, types);

    internal void ReportHole(Diagnostic diagnostic, SyntaxNode root, IReadOnlyList<SyntaxNode> causes, bool besideJoins = false,
        SyntaxNode? branchJoin = null) =>
        _holes.Add((diagnostic, root, causes, besideJoins, branchJoin));

    internal void ReportHole(Diagnostic diagnostic, SyntaxView root, IReadOnlyList<SyntaxView> causes, bool besideJoins = false,
        SyntaxView? branchJoin = null) =>
        _holes.Add((diagnostic, root.Node, causes.Select(c => c.Node).ToArray(), besideJoins, branchJoin?.Node));

    private readonly Dictionary<SyntaxNode, IReadOnlyList<BoundSite>> _scopes = new(ByReference.Instance);

    /// <summary>Keeps the sites of <paramref name="root"/> as the typing walk last saw them, so the scope at a node is
    /// read without walking the root again.</summary>
    internal void RecordScopes(SyntaxNode root, IReadOnlyList<BoundSite> sites) => _scopes[root] = sites;

    internal void RecordScopes(SyntaxView root, IReadOnlyList<BoundSite> sites) => _scopes[root.Node] = sites;

    /// <summary>The sites the typing walk saw under <paramref name="root"/>; none when it typed no such root.</summary>
    internal IReadOnlyList<BoundSite> ScopesOf(SyntaxNode root) =>
        _scopes.TryGetValue(root, out var sites) ? sites : [];

    internal IReadOnlyList<BoundSite> ScopesOf(SyntaxView root) => ScopesOf(root.Node);

    private Dictionary<(TransitionSyntax Decoration, int At), BoundFacts>? _overloads;
    private List<BoundFacts>? _secondaryFacts;

    internal BoundFacts? FactsFor(TransitionFold.LentTransition lent) =>
        lent.Decoration is { } decoration && _overloads?.TryGetValue((decoration, lent.At), out var facts) == true
            ? facts : null;

    internal BoundFacts ForOverload((TransitionSyntax Decoration, int At) key)
    {
        _overloads ??= [];
        if (!_overloads.TryGetValue(key, out var facts))
        {
            _overloads[key] = facts = new BoundFacts(Module);
            (_secondaryFacts ??= []).Add(facts);
        }
        return facts;
    }

    internal IReadOnlyList<BoundFacts> SecondaryFacts => (IReadOnlyList<BoundFacts>?)_secondaryFacts ?? [];

    internal void RetractHoles(SyntaxNode root) => _holes.RemoveAll(hole => ReferenceEquals(hole.Root, root));

    internal void RetractHoles(SyntaxView root) => RetractHoles(root.Node);

    internal void IncludeOverloadDiagnostics()
    {
        foreach (var facts in SecondaryFacts)
            _holes.AddRange(facts._holes);
    }

    private readonly record struct SiteKey(SyntaxKind Kind, SourceLocation Location, SourceLocation? End, int Segments)
    {
        public static SiteKey Of(SyntaxNode node)
        {
            var view = SyntaxView.Of(node);
            var segments = view switch
            {
                QualifiedNameExpressionSyntax path => path.Parts.Count,
                CasePatternSyntax c => c.Parts.Count,
                _ => 0,
            };
            return new(node.Kind, view?.Location ?? node.Location, view?.End ?? node.EndLocation, segments);
        }
    }

    private sealed class ByReference : IEqualityComparer<SyntaxNode>
    {
        public static readonly ByReference Instance = new();

        public bool Equals(SyntaxNode? x, SyntaxNode? y) => ReferenceEquals(x, y);

        public int GetHashCode(SyntaxNode obj) => RuntimeHelpers.GetHashCode(obj);
    }

    /// <summary>A fact per node, kept on the node itself and lazily indexed at its place on first place-based lookup.
    /// <see cref="Set"/> and <see cref="Forget"/> apply to both; the indexer and <see cref="Remove"/> apply only to the node.</summary>
    private sealed class NodeTable<T> : IEnumerable<KeyValuePair<SyntaxNode, T>>
    {
        private Dictionary<SyntaxNode, T>? _byNode;
        private Dictionary<SiteKey, T>? _bySite;
        private HashSet<SyntaxNode>? _nodeOnly;

        public T this[SyntaxNode node]
        {
            set
            {
                _byNode ??= new(ByReference.Instance);
                _byNode[node] = value;
                if (_bySite is null)
                {
                    _nodeOnly ??= new(ByReference.Instance);
                    _nodeOnly.Add(node);
                }
            }
        }

        public IEnumerable<T> Values => _byNode is null ? Array.Empty<T>() : _byNode.Values;

        public void Set(SyntaxNode node, T value)
        {
            _byNode ??= new(ByReference.Instance);
            _byNode[node] = value;
            _nodeOnly?.Remove(node);
            if (_bySite is not null)
                _bySite[SiteKey.Of(node)] = value;
        }

        public void Forget(SyntaxNode node)
        {
            _byNode?.Remove(node);
            _nodeOnly?.Remove(node);
            _bySite?.Remove(SiteKey.Of(node));
        }

        public bool Remove(SyntaxNode node)
        {
            if (_byNode is null) return false;
            if (_bySite is null)
            {
                // Preserve pre-existing site entry if node was previously written via Set before Remove.
                if (_nodeOnly is null || !_nodeOnly.Remove(node))
                {
                    if (_byNode.TryGetValue(node, out var existing))
                    {
                        EnsureSiteIndex();
                        _byNode.Remove(node);
                        return true;
                    }
                }
            }
            return _byNode.Remove(node);
        }

        public bool TryGetValue(SyntaxNode node, out T value)
        {
            if (_byNode is not null)
                return _byNode.TryGetValue(node, out value!);
            value = default!;
            return false;
        }

        public bool TryGetAt(SyntaxNode node, out T value)
        {
            if (_bySite is null)
            {
                if (_byNode is null || _byNode.Count == 0)
                {
                    value = default!;
                    return false;
                }
                EnsureSiteIndex();
            }
            return _bySite!.TryGetValue(SiteKey.Of(node), out value!);
        }

        public bool ContainsKey(SyntaxNode node) => _byNode is not null && _byNode.ContainsKey(node);

        public bool ContainsAt(SyntaxNode node)
        {
            if (_bySite is null)
            {
                if (_byNode is null || _byNode.Count == 0)
                    return false;
                EnsureSiteIndex();
            }
            return _bySite!.ContainsKey(SiteKey.Of(node));
        }

        private void EnsureSiteIndex()
        {
            var site = new Dictionary<SiteKey, T>(_byNode?.Count ?? 0);
            if (_byNode is not null)
            {
                foreach (var pair in _byNode)
                {
                    if (_nodeOnly is not null && _nodeOnly.Contains(pair.Key))
                        continue;
                    site[SiteKey.Of(pair.Key)] = pair.Value;
                }
            }
            _bySite = site;
        }

        public IEnumerator<KeyValuePair<SyntaxNode, T>> GetEnumerator() =>
            (_byNode ?? (IEnumerable<KeyValuePair<SyntaxNode, T>>)Array.Empty<KeyValuePair<SyntaxNode, T>>()).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>A mark per node, kept on the node itself and lazily indexed at its place.</summary>
    private sealed class NodeSet
    {
        private HashSet<SyntaxNode>? _byNode;
        private HashSet<SiteKey>? _bySite;

        public void Include(SyntaxNode node)
        {
            _byNode ??= new(ByReference.Instance);
            _byNode.Add(node);
            _bySite?.Add(SiteKey.Of(node));
        }

        public void Forget(SyntaxNode node)
        {
            _byNode?.Remove(node);
            _bySite?.Remove(SiteKey.Of(node));
        }

        public bool Contains(SyntaxNode node) => _byNode is not null && _byNode.Contains(node);

        public bool ContainsAt(SyntaxNode node)
        {
            if (_bySite is null)
            {
                if (_byNode is null || _byNode.Count == 0)
                    return false;
                var site = new HashSet<SiteKey>();
                foreach (var n in _byNode)
                    site.Add(SiteKey.Of(n));
                _bySite = site;
            }
            return _bySite.Contains(SiteKey.Of(node));
        }
    }
}
