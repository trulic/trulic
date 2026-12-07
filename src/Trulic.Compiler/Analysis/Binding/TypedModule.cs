using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The implicit conversion the conversion lattice applies where a value fills
/// a slot (docs/language-reference.md, "Type inference"). The emitter spells
/// each one.
/// </summary>
internal abstract record Conversion
{
    private Conversion() { }

    /// <summary>The value has the slot's type.</summary>
    internal sealed record None : Conversion
    {
        public static readonly None Instance = new();
    }

    /// <summary>An <c>Integer</c> fills a <c>Decimal</c> slot.</summary>
    internal sealed record Widen(string From, string To) : Conversion;

    /// <summary>An alias fills a slot of a type along its chain:
    /// <paramref name="Hops"/> <c>.Value</c> reads.</summary>
    internal sealed record ToBase(int Hops) : Conversion;

    /// <summary>A value of a type along an alias's chain fills a slot of the
    /// alias, <paramref name="Hops"/> links up: the alias checks it.</summary>
    internal sealed record ToAlias(int Hops) : Conversion;

    /// <summary>A shape or an entity fills a slot of a trait it declares.</summary>
    internal sealed record ToTrait(BoundType Trait) : Conversion;

    /// <summary>A value fills a slot of a union that lists its type as a
    /// case, or that a pattern narrowed it out of (#1241, D8): the union's
    /// conversion for <paramref name="Case"/>.</summary>
    internal sealed record ToCase(BoundType Union, string Case) : Conversion;

    /// <summary>Two steps of the lattice, taken in order: an alias read
    /// through its chain and then widened (<c>Age</c> at <c>Decimal</c>), or a
    /// number widened and then entering an alias (<c>Integer</c> at
    /// <c>type Money: Decimal</c>).</summary>
    internal sealed record Path(Conversion First, Conversion Then) : Conversion;
}

/// <summary>What a name resolves to (D15). Every reader takes this answer and
/// looks no spelling up again.</summary>
internal abstract record Symbol
{
    private Symbol() { }

    internal sealed record Parameter(string Name) : Symbol;

    internal sealed record Let(string Name, LetStatement Statement) : Symbol;

    internal sealed record LambdaParam(string Name, LambdaExpr Lambda) : Symbol;

    /// <summary>A name a match arm or a table row pattern binds, at
    /// <paramref name="Binder"/>.</summary>
    internal sealed record ArmBinder(string Name, AstNode Binder) : Symbol;

    /// <summary>A name a <c>verify … forall</c> block binds.</summary>
    internal sealed record ForallBinder(string Name, ForallBinding Binding) : Symbol;

    /// <summary>A member of the value a predicate or a check reads its fields
    /// from: an <c>is { … }</c> subject or a shape's own field.</summary>
    internal sealed record Field(string Name) : Symbol;

    internal sealed record Capability(string Name) : Symbol;

    /// <summary>A declaration, by the module that declares it.</summary>
    internal sealed record Declaration(string Module, string Name) : Symbol;

    /// <summary>A variant of a union, an enum or an error.</summary>
    internal sealed record Variant(BoundType Owner, string Name) : Symbol;

    /// <summary>A named example of a shape or an entity.</summary>
    internal sealed record Example(BoundType Owner, string Name) : Symbol;

    /// <summary>A member read off a value: a field, an example's field, or
    /// an intrinsic member. <paramref name="Owner"/> is the type it is read
    /// from.</summary>
    internal sealed record Member(BoundType? Owner, string Name) : Symbol
    {
        /// <summary>The type whose example roots the path, for a member read
        /// through an example (<c>L.Item.One.Part</c>): the path names that
        /// type as <see cref="Example"/> does (#1441).</summary>
        public BoundType? ExampleOwner { get; init; }
    }

    /// <summary>A transition entry, named by a transition verify row's head.</summary>
    internal sealed record Transition(BoundType? Owner, string Name) : Symbol;

    /// <summary>A built-in type or a built-in value name: <c>Some</c>,
    /// <c>List.Repeat</c>, a scalar constructor.</summary>
    internal sealed record BuiltIn(string Name) : Symbol;
}

/// <summary>
/// The typed table for one module: what every node's type is, which
/// conversion the lattice applies where it fills a slot, and what every name
/// resolves to. <see cref="Typer"/> builds it once for each module, and every
/// reader takes this answer (#1241).
/// </summary>
internal sealed class TypedModule
{
    private readonly Dictionary<AstNode, BoundType?> _types = new(ByReference.Instance);
    private readonly Dictionary<AstNode, Conversion> _conversions = new(ByReference.Instance);
    private readonly Dictionary<AstNode, Symbol> _symbols = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType?> _typesAt = new();
    private readonly Dictionary<SiteKey, Conversion> _conversionsAt = new();
    private readonly Dictionary<AstNode, BoundType> _slots = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType> _slotsAt = new();
    private readonly Dictionary<SiteKey, Symbol> _symbolsAt = new();
    private readonly Dictionary<SiteKey, Symbol> _pathHeadsAt = new();
    private readonly Dictionary<(LambdaExpr Lambda, int Index), BoundType?> _lambdaParameters = new(LambdaKey.Instance);
    private readonly Dictionary<SiteKey, BoundType?> _lambdaParametersAt = new();
    private readonly Dictionary<(SourceLocation At, int Parts), BoundType> _pathPrefixes = new();
    private readonly Dictionary<SourceLocation, (int Parts, Symbol.Variant Case)> _pathPrefixCases = new();
    private readonly Dictionary<SourceLocation, int> _caseMemberLacks = new();
    private readonly HashSet<SourceLocation> _rejectionHeads = new();
    private readonly Dictionary<SourceLocation, (int Parts, BoundTypeIdentity.Declared Owner)> _pathPrefixRejections = new();
    private readonly Dictionary<AstNode, BoundType> _receivers = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType> _receiversAt = new();
    private readonly List<(Diagnostic Diagnostic, AstNode Root, IReadOnlyList<AstNode> Causes, bool BesideJoins, AstNode? BranchJoin)> _holes = [];
    private readonly Dictionary<AstNode, Hole> _holeNodes = new(ByReference.Instance);
    private readonly Dictionary<FieldAssignment, BoundType?> _fieldOwners = new(ByReference.Instance);

    internal TypedModule(ModuleDecl module) => Module = module;

    internal ModuleDecl Module { get; }

    /// <summary>The errors the typing pass reports, each at a node it could
    /// not type or resolve, one for each cause.</summary>
    internal IEnumerable<Diagnostic> Diagnostics => _holes.Select(hole => hole.Diagnostic);

    /// <summary>The typing errors that no error of
    /// <paramref name="errors"/> causes. A hole is another rule's cascade only
    /// when that rule's error lies in what the hole reads: the statement that
    /// holds it, or a binding its names read (<see cref="Hole.Causes"/>). An
    /// independent hole in the same body still reports (Codex P3).
    /// A join refusal is never the cause of a slot refusal whose value type
    /// and slot type are both known, and neither is any error in another
    /// result of a merge whose join is refused (§3.3.1, #1473).</summary>
    internal IEnumerable<(Diagnostic Diagnostic, AstNode? BranchJoin)> DiagnosticsBeside(IReadOnlyList<Diagnostic> errors, ModuleAnalysis analysis) =>
        _holes.Where(hole => !errors.Any(error => hole.Causes.Any(cause => Within(error.Location, cause)
                && !(hole.BesideJoins && (IsJoinRefusal(error, cause)
                    || InAnotherResult(error.Location, hole.Diagnostic.Location, cause, errors, analysis))))))
            .Select(hole => (hole.Diagnostic, hole.BranchJoin));

    /// <summary>Whether <paramref name="error"/> refuses the join of a merge
    /// no slot types: a list literal with no slot whose elements mix types
    /// (TRULIC2121), or the refusal of a branch the pass found to disagree,
    /// matched by its place and the code that refusal has (TRULIC2146,
    /// TRULIC2147 or TRULIC2115), so another rule's error at that place is
    /// none.</summary>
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

    /// <summary>Whether <paramref name="error"/> and <paramref name="hole"/>
    /// lie in two different results of a merge within
    /// <paramref name="within"/> whose join is refused: each result is
    /// judged as it stands alone. The results are the ones the join reads,
    /// one level down (<see cref="Typer.BranchResults"/>).</summary>
    private bool InAnotherResult(SourceLocation error, SourceLocation hole, AstNode within, IReadOnlyList<Diagnostic> errors,
        ModuleAnalysis analysis)
    {
        IReadOnlyList<AstNode>? ResultsOf(AstNode node) => node switch
        {
            ListExpr { Elements.Count: > 1 } list when SlotAt(list) is null && errors.Any(other =>
                other.Code == DiagnosticCodes.ListLiteralNeedsElementType && other.Location == list.Location) => list.Elements,
            _ when JoinEntry(node) is { } entry && DisagreementAt(node, entry.Disagreement) is { } disagreement
                && errors.Any(other => other.Location == disagreement.Result.Location) => [.. Typer.BranchResults(node)],
            _ => null,
        };
        // A nested branch joins through the merge that holds it; where its
        // own results disagree as its join judges them (a refused
        // construction at its agreeing instance), each of them is a result
        // too.
        IReadOnlyList<AstNode>? Disagreeing(AstNode branch)
        {
            if (!ResultFlow.Branches(branch)) return null;
            var inner = Typer.BranchResults(branch).ToList();
            var joined = Typer.JoinTypes(inner, TypeOf, this, analysis);
            var types = inner.Select(result => joined is not null && joined.TryGetValue(result, out var type) ? type : TypeOf(result)).ToList();
            return types is [{ } first, _, ..] && types.All(type => type is not null)
                && types.Any(type => !ModuleAnalysis.SameType(type!, first)) ? inner : null;
        }
        for (var results = ResultsOf(within); results is not null
             && results.FirstOrDefault(result => Within(error, result)) is { } errorIn
             && results.FirstOrDefault(result => Within(hole, result)) is { } holeIn;)
        {
            if (!ReferenceEquals(errorIn, holeIn))
                return true;
            results = Disagreeing(holeIn);
        }
        return (within.End is null || Within(error, within) && Within(hole, within))
            && AstWalk.Children(within).Any(child => InAnotherResult(error, hole, child, errors, analysis));
    }

    private bool MixedListAt(AstNode node, SourceLocation at) =>
        node is ListExpr { Elements.Count: > 1 } list && list.Location == at && SlotAt(list) is null
        || (node.End is null || Within(at, node)) && AstWalk.Children(node).Any(child => MixedListAt(child, at));

    private HashSet<(SourceLocation, string)>? _joinRefusals;

    /// <summary>A node the typing pass could not type: whether its cause is
    /// another hole it follows (a cascade, which reports nothing of its own),
    /// and the nodes whose errors would cause it.</summary>
    internal sealed record Hole(bool Cascade, IReadOnlyList<AstNode> Causes);

    /// <summary>The hole at <paramref name="node"/>, or null where the pass
    /// typed it.</summary>
    internal Hole? HoleAt(AstNode node) => _holeNodes.TryGetValue(node, out var hole) ? hole : null;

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
        _holeNodes[node] = hole;
        _holesAt[SiteKey.Of(node)] = hole;
    }

    private readonly Dictionary<SiteKey, Hole> _holesAt = new();

    /// <summary>The hole at <paramref name="node"/>'s place: a reader that
    /// holds a rewritten copy of the node (the emitter) finds it there.</summary>
    internal Hole? HoleAtPlace(AstNode node) =>
        HoleAt(node) ?? (_holesAt.TryGetValue(SiteKey.Of(node), out var hole) ? hole : null);

    /// <summary>
    /// The record whose field <paramref name="field"/> names, where no
    /// expression around the assignment gives it: an <c>is { … }</c>
    /// expectation's field (the row's result, or the record a transition row
    /// runs on), and a transition arrow's or a fact's <c>with</c> update (the
    /// record the block governs). Null as the owner where the pass could not
    /// type it; false where the assignment is none of these.
    /// <para>
    /// The typing pass reads it to type the value at its field, and
    /// <see cref="FieldNameAnalyzer"/> reads it to refuse a name the record
    /// does not declare (#1353), so the two read one owner.
    /// </para>
    /// </summary>
    internal bool TryGetFieldOwner(FieldAssignment field, out BoundType? owner) =>
        _fieldOwners.TryGetValue(field, out owner);

    internal void RecordFieldOwner(FieldAssignment field, BoundType? owner) => _fieldOwners[field] = owner;

    private static bool Within(SourceLocation at, AstNode root)
    {
        var end = root.End ?? root.Location;
        return Compare(at, root.Location) >= 0 && Compare(at, end) <= 0;
    }

    private static int Compare(SourceLocation a, SourceLocation b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

    /// <summary>
    /// Whether the table holds an entry for <paramref name="node"/>, and the
    /// type it records: null for <c>Error</c>.
    /// </summary>
    internal bool TryGetType(AstNode node, out BoundType? type)
    {
        if (_types.TryGetValue(node, out type)) return true;
        return _typesAt.TryGetValue(SiteKey.Of(node), out type);
    }

    /// <summary>The type recorded for this very node, not one at its place.</summary>
    internal BoundType? RecordedTypeOf(AstNode node) =>
        _types.TryGetValue(node, out var type) ? type : null;

    /// <summary>The type of <paramref name="node"/>, or null where the table
    /// records <c>Error</c> or holds no entry. A reader that cannot use a
    /// type stays quiet on null, because the node carries a diagnostic.</summary>
    internal BoundType? TypeOf(AstNode node) =>
        TryGetType(node, out var type) ? type : null;

    /// <summary>The conversion at <paramref name="node"/>; <see cref="Conversion.None"/>
    /// where it fills no slot or fills one as it is.</summary>
    internal Conversion ConversionAt(AstNode node) =>
        _conversions.TryGetValue(node, out var conversion)
            ? conversion
            : _conversionsAt.TryGetValue(SiteKey.Of(node), out conversion)
                ? conversion
                : Conversion.None.Instance;

    /// <summary>The conversion recorded for this very node, not one at its
    /// place; null where none is.</summary>
    internal Conversion? RecordedConversionOf(AstNode node) =>
        _conversions.TryGetValue(node, out var conversion) ? conversion : null;

    /// <summary>The slot the typing pass checked <paramref name="node"/>
    /// against, whose conversion <see cref="ConversionAt"/> records; null
    /// where it checked the node at no slot.</summary>
    internal BoundType? SlotAt(AstNode node) =>
        _slots.TryGetValue(node, out var slot)
            ? slot
            : _slotsAt.TryGetValue(SiteKey.Of(node), out slot) ? slot : null;

    internal BoundType? ComparisonSlotAt(AstNode node) => SlotAt(node) ?? MisfitSlotAt(node);

    /// <summary>The conversion the typing pass recorded where it checked
    /// <paramref name="node"/>, of type <paramref name="source"/>, against
    /// <paramref name="target"/>; null where it checked the node at no such
    /// slot or typed it otherwise, so a reader asks the lattice for a
    /// position the table does not hold.</summary>
    internal Conversion? ConversionChecked(AstNode node, BoundType source, BoundType target) =>
        SlotAt(node) is { } slot && ModuleAnalysis.SameType(slot, target)
        && TypeOf(node) is { } type && ModuleAnalysis.SameType(type, source)
            ? ConversionAt(node)
            : null;

    /// <summary>One result of a value at a slot: the node, the type the table
    /// gives it (null where it gives none), and the part of the slot it
    /// fills.</summary>
    internal sealed record ResultAt(AstNode Node, BoundType? Type, BoundType Slot);

    /// <summary>
    /// The results <paramref name="value"/> gives at <paramref name="slot"/>,
    /// each with the type this table records for it (#1241, AC4). A value
    /// that branches gives each of its results (<see cref="ResultFlow.Leaves"/>);
    /// where a branch lies below it, a <c>Some</c> at an <c>Option</c> gives
    /// its payload at the payload, a list builder at a <c>List</c>
    /// (<see cref="ListBuilders"/>) each part at its part of the list, and a
    /// <c>map</c> at a <c>List</c> its callback's results at the element. A
    /// value with no branch below it is its own result at the slot. Read by
    /// the rules that judge a slot result by result: a <c>fold</c> step's body
    /// at its accumulator, a branching intrinsic argument, a <c>Some</c>, and
    /// an <c>==</c> operand at the other's type.
    /// A caller that checks whether a list builder fills its own slot also
    /// reads the parts when there is no branch below it.
    /// </summary>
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
        _conversions.ContainsKey(node) || _conversionsAt.ContainsKey(SiteKey.Of(node));

    /// <summary>What <paramref name="name"/> resolves to, or null where it
    /// names nothing.</summary>
    internal Symbol? SymbolOf(AstNode name) =>
        _symbols.TryGetValue(name, out var symbol)
            ? symbol
            : _symbolsAt.TryGetValue(SiteKey.Of(name), out symbol) ? symbol : null;

    /// <summary>Every name the typing pass resolved, with what it resolves
    /// to, in no set order.</summary>
    internal IEnumerable<(AstNode Node, Symbol Symbol)> ResolvedNames =>
        _symbols.Select(entry => (entry.Key, entry.Value));

    /// <summary>Every record or variant construction the typing pass typed,
    /// with its type, in no set order.</summary>
    internal IEnumerable<(ConstructExpr Node, BoundType Type)> TypedConstructions =>
        _types.Where(entry => entry.Key is ConstructExpr && entry.Value is not null)
            .Select(entry => ((ConstructExpr)entry.Key, entry.Value!));

    /// <summary>Types recorded at use sites, including contextual slots and
    /// the owners of resolved members, examples and variants.</summary>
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

    /// <summary>The type of the parameter of <paramref name="lambda"/>.</summary>
    internal bool TryGetLambdaParameter(LambdaExpr lambda, out BoundType? type) =>
        _lambdaParameters.TryGetValue((lambda, 0), out type)
        || _lambdaParametersAt.TryGetValue(SiteKey.Of(lambda), out type);

    /// <summary>Records the type the name of an unannotated <c>let</c> holds
    /// where its value's syntax alone reads a generic declaration without its
    /// type arguments: the pass's type for the value, or none
    /// (<see cref="BoundSites"/> reads it).</summary>
    internal void RecordLetScope(SourceLocation let, string name, TypeRef? type) => _letScopes[(let, name)] = type;

    /// <summary>The type <see cref="RecordLetScope"/> recorded for the
    /// <c>let</c> of <paramref name="name"/> at <paramref name="let"/>.</summary>
    internal bool TryGetLetScope(SourceLocation let, string name, out TypeRef? type) =>
        _letScopes.TryGetValue((let, name), out type);

    private readonly Dictionary<(SourceLocation, string), TypeRef?> _letScopes = new();

    internal void RecordType(AstNode node, BoundType? type)
    {
        _types[node] = type;
        _typesAt[SiteKey.Of(node)] = type;
    }

    private readonly Dictionary<AstNode, BoundType?> _patternSlots = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType?> _patternSlotsAt = new();

    /// <summary>
    /// The type of the value a pattern position matches (#1241): the
    /// subject at the top of an arm, a variant's payload field, an
    /// <c>Option</c>'s type argument in <c>Some(…)</c>, a destructured field.
    /// The typing pass checks the position's pattern against it; every rule
    /// that judges a position reads it here (<see cref="PatternPositions"/>),
    /// so no rule types a position again. Null where the pass could not type
    /// the position, or the node is no pattern position.
    /// </summary>
    internal BoundType? PatternSlotOf(AstNode node) =>
        _patternSlots.TryGetValue(node, out var slot)
            ? slot
            : _patternSlotsAt.TryGetValue(SiteKey.Of(node), out slot) ? slot : null;

    /// <summary>Whether <paramref name="binder"/> is a name a pattern's
    /// refusal leaves unread: one written in a positional pattern on a type
    /// case beyond the one name the refusal reads (§3.5.3). A read of it
    /// follows from that refusal, so no rule refuses what it reads. A callback
    /// or a binder over a name that has no type is one too, and so is that
    /// name's own <c>let</c> (§3.15.3).</summary>
    internal bool FollowsARefusedPattern(AstNode binder) => _refusedPatternBinders.Contains(binder);

    internal void RecordRefusedPatternBinder(AstNode binder) => _refusedPatternBinders.Add(binder);

    private readonly HashSet<AstNode> _refusedPatternBinders = new(ByReference.Instance);

    internal void RecordPatternSlot(AstNode node, BoundType? slot)
    {
        _patternSlots[node] = slot;
        _patternSlotsAt[SiteKey.Of(node)] = slot;
    }

    internal sealed record ScalarPatternMeaning(
        BoundType Scalar,
        BoundType Position,
        IReadOnlyList<BoundType> AliasPath);

    private readonly Dictionary<AstNode, ScalarPatternMeaning> _scalarPatterns = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, ScalarPatternMeaning> _scalarPatternsAt = new();

    /// <summary>The scalar-pattern meaning the typing pass resolved at this
    /// pattern position, including the declared position and its alias path.</summary>
    internal ScalarPatternMeaning? ScalarPatternOf(AstNode pattern) =>
        _scalarPatterns.TryGetValue(pattern, out var meaning)
            ? meaning
            : _scalarPatternsAt.TryGetValue(SiteKey.Of(pattern), out meaning) ? meaning : null;

    internal void RecordScalarPattern(AstNode pattern, ScalarPatternMeaning meaning)
    {
        _scalarPatterns[pattern] = meaning;
        _scalarPatternsAt[SiteKey.Of(pattern)] = meaning;
    }

    /// <summary>Records the type of a node the walk builds to ask a
    /// question, by reference only, so it is never found by place.</summary>
    internal void RecordTransient(AstNode node, BoundType type) => _types[node] = type;

    private readonly HashSet<AstNode> _usedAtTwoTypes = new(ByReference.Instance);

    /// <summary>A value whose uses give it two types, reported at the value
    /// by the typing pass (#1241, D1).</summary>
    internal void RecordUsedAtTwoTypes(AstNode value) => _usedAtTwoTypes.Add(value);

    internal bool UsedAtTwoTypes(AstNode value) => _usedAtTwoTypes.Contains(value);

    private readonly HashSet<AstNode> _operands = new(ByReference.Instance);
    private readonly HashSet<SiteKey> _operandsAt = new();

    /// <summary>An operand of a binary operator, typed by the other operand
    /// (#751): the host reads it as the operator's scalar, so its slot is no
    /// landing. <c>n &gt; 1000</c> at <c>n: Small</c> runs as
    /// <c>n.Value &gt; 1000</c>.</summary>
    internal void RecordOperand(AstNode operand)
    {
        _operands.Add(operand);
        _operandsAt.Add(SiteKey.Of(operand));
    }

    /// <summary>Whether <paramref name="node"/> is an operand of a binary
    /// operator (<see cref="RecordOperand"/>).</summary>
    internal bool IsOperand(AstNode node) =>
        _operands.Contains(node) || _operandsAt.Contains(SiteKey.Of(node));

    private readonly HashSet<AstNode> _ownTypeSeeds = new(ByReference.Instance);
    private readonly HashSet<SiteKey> _ownTypeSeedsAt = new();

    /// <summary>A <c>fold</c> seed that does not take the fold's slot
    /// (<see cref="NumericNarrowingAnalyzer.SeedTakesTheSlot"/>): the fold
    /// accumulates at the seed's own type and only its result enters the
    /// slot, so the seed's slot is no landing. The typer gives most such seeds
    /// the slot with every alias read through; a <c>None</c> seed takes the
    /// <c>Option</c> the slot owner publishes and an integer literal the numeric
    /// accumulator, and the emitter lowers each at its base.</summary>
    internal void RecordOwnTypeSeed(AstNode seed)
    {
        _ownTypeSeeds.Add(seed);
        _ownTypeSeedsAt.Add(SiteKey.Of(seed));
    }

    /// <summary>Whether <paramref name="node"/> is a seed
    /// <see cref="RecordOwnTypeSeed"/> recorded.</summary>
    internal bool IsOwnTypeSeed(AstNode node) =>
        _ownTypeSeeds.Contains(node) || _ownTypeSeedsAt.Contains(SiteKey.Of(node));

    private readonly HashSet<AstNode> _mappedResults = new(ByReference.Instance);
    private readonly HashSet<SiteKey> _mappedResultsAt = new();

    /// <summary>A node a <c>map</c> callback's result flows through, where
    /// the result does not fill the element of the list the call fills: the
    /// emitter writes the callback as it is and converts the list the call
    /// returns, so no part of the result is a landing; the call is.</summary>
    internal void RecordMappedResult(AstNode result)
    {
        _mappedResults.Add(result);
        _mappedResultsAt.Add(SiteKey.Of(result));
    }

    /// <summary>Whether <paramref name="node"/> is a result
    /// <see cref="RecordMappedResult"/> recorded.</summary>
    internal bool IsMappedResult(AstNode node) =>
        _mappedResults.Contains(node) || _mappedResultsAt.Contains(SiteKey.Of(node));

    private readonly Dictionary<AstNode, BoundType> _pins = new(ByReference.Instance);

    /// <summary>An unannotated <c>let</c> whose value took its type from a
    /// use in the body (#1241, D1, D4): the slot rules judge the value at it
    /// as at an annotation.</summary>
    internal void RecordPin(LetStatement let, BoundType type)
    {
        _pins[let] = type;
        _pinsAt[SiteKey.Of(let)] = type;
        _pinnedValues.Add(let.Value);
    }

    private readonly Dictionary<SiteKey, BoundType> _pinsAt = [];

    private readonly HashSet<AstNode> _pinnedValues = new(ByReference.Instance);

    /// <summary>Whether a value is that of a <c>let</c> a use typed.</summary>
    internal bool IsPinnedValue(AstNode value) => _pinnedValues.Contains(value);

    /// <summary>The pin of a <c>let</c>, also of the emitter's copy of the
    /// same statement, which it finds by site.</summary>
    internal BoundType? PinOf(LetStatement let) =>
        _pins.TryGetValue(let, out var type) || _pinsAt.TryGetValue(SiteKey.Of(let), out type) ? type : null;

    internal void ForgetTransient(AstNode node) => _types.Remove(node);

    /// <summary>Forgets what a round of the binding rounds recorded for
    /// <paramref name="node"/>: its type, at the node and at its place, its
    /// list slot and join, a pin, a read merge, a use at two types and a
    /// binder's refused-pattern mark, so the
    /// rounds can start again. Conversions, misfits, value slots and refused
    /// instances are not cleared here: a refused instance stays until the last
    /// cycle refuses that construction again.</summary>
    internal void ForgetRound(AstNode node)
    {
        _types.Remove(node);
        _typesAt.Remove(SiteKey.Of(node));
        _unslottedLists.Remove(SiteKey.Of(node));
        ForgetJoin(node);
        _readMerges.Remove(SiteKey.Of(node));
        _usedAtTwoTypes.Remove(node);
        _refusedPatternBinders.Remove(node);
        if (node is not LetStatement let) return;
        _pins.Remove(let);
        _pinsAt.Remove(SiteKey.Of(let));
        _pinnedValues.Remove(let.Value);
    }

    private readonly HashSet<AstNode> _unwraps = new(ByReference.Instance);
    private readonly HashSet<SiteKey> _unwrapsAt = new();

    /// <summary>Whether <paramref name="node"/> reads an <c>Option</c> a
    /// guard proves holds a value as its payload (#1360): the table types the
    /// read as the payload, and the emitter spells <c>.Value</c> after it.</summary>
    internal bool Unwraps(AstNode node) =>
        _unwraps.Contains(node) || _unwrapsAt.Contains(SiteKey.Of(node));

    internal void RecordUnwrap(AstNode node, bool unwraps)
    {
        if (unwraps)
        {
            _unwraps.Add(node);
            _unwrapsAt.Add(SiteKey.Of(node));
        }
        else
        {
            _unwraps.Remove(node);
            _unwrapsAt.Remove(SiteKey.Of(node));
        }
    }

    internal void RecordConversion(AstNode node, Conversion conversion, BoundType? slot = null)
    {
        _conversions[node] = conversion;
        _conversionsAt[SiteKey.Of(node)] = conversion;
        if (slot is null)
        {
            _slots.Remove(node);
            _slotsAt.Remove(SiteKey.Of(node));
            return;
        }
        _slots[node] = slot;
        _slotsAt[SiteKey.Of(node)] = slot;
    }

    /// <summary>The slot the typing pass checked <paramref name="node"/>
    /// against where the node's type does not convert to it; null where the
    /// node fits its slot, or fills none.</summary>
    internal BoundType? MisfitSlotAt(AstNode node) =>
        _misfits.TryGetValue(node, out var slot) ? slot
            : _misfitsAt.TryGetValue(SiteKey.Of(node), out slot) ? slot : null;

    internal void RecordMisfit(AstNode node, BoundType slot)
    {
        _misfits[node] = slot;
        _misfitsAt[SiteKey.Of(node)] = slot;
    }

    internal void ForgetMisfit(AstNode node)
    {
        _misfits.Remove(node);
        _misfitsAt.Remove(SiteKey.Of(node));
    }

    private readonly Dictionary<AstNode, BoundType> _misfits = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, BoundType> _misfitsAt = new();

    private readonly Dictionary<AstNode, IReadOnlyList<RowSlot>> _rows = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, IReadOnlyList<RowSlot>> _rowsAt = new();
    private readonly Dictionary<AstNode, RowSlot> _rowArguments = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, RowSlot> _rowArgumentsAt = new();

    /// <summary>
    /// The slots the typing pass bound a verify-shaped row's inputs to
    /// (#1241, AC4): a function row's positional inputs against the declared
    /// parameters and then the capabilities, followed by its named capability
    /// inputs; a transition row's head arguments from the receiver on; a type
    /// alias row's one input. A slot nothing declares a type for is in the
    /// list with a null type. Empty for a row the pass did not bind.
    /// </summary>
    internal IReadOnlyList<RowSlot> RowSlotsOf(VerifyAssertion assertion) =>
        _rows.TryGetValue(assertion, out var slots)
            ? slots
            : _rowsAt.TryGetValue(SiteKey.Of(assertion), out slots) ? slots : [];

    /// <summary>The ordered row slots with the expressions from
    /// <paramref name="assertion"/>. An emission rewrite can replace an input
    /// AST after typing; slot identity still comes from this table.</summary>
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

    /// <summary>The slot a row argument binds into: the positional input, or
    /// the named capability input whose value <see cref="RowSlot.Input"/>
    /// is. Null for an argument that binds into no slot.</summary>
    internal RowSlot? RowSlotOf(AstNode argument) =>
        _rowArguments.TryGetValue(argument, out var slot)
            ? slot
            : _rowArgumentsAt.TryGetValue(SiteKey.Of(argument), out slot) ? slot : null;

    /// <summary>A positional input can change node kind during qualification.
    /// Its source location identifies the input within this row's typed slots.</summary>
    internal RowSlot? RowSlotOf(VerifyAssertion assertion, AstNode argument) =>
        RowSlotOf(argument) ?? (argument is FieldAssignment ? null
            : RowSlotsOf(assertion).FirstOrDefault(slot => slot.Input.Location == argument.Location));

    internal void RecordRow(VerifyAssertion assertion, IReadOnlyList<(AstNode Argument, RowSlot Slot)> slots)
    {
        var list = new List<RowSlot>(slots.Count);
        foreach (var (argument, slot) in slots)
        {
            list.Add(slot);
            _rowArguments[argument] = slot;
            _rowArgumentsAt[SiteKey.Of(argument)] = slot;
        }
        _rows[assertion] = list;
        _rowsAt[SiteKey.Of(assertion)] = list;
    }

    private readonly Dictionary<AstNode, (BranchJoin Join, BranchDisagreement? Disagreement)> _joins = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, (BranchJoin Join, BranchDisagreement? Disagreement)> _joinsAt = new();

    /// <summary>The join of the results of a branch no slot types, as the
    /// typing pass judged it (<see cref="BranchJoin"/>); null for a branch a
    /// slot types, or one the pass did not join.</summary>
    internal BranchJoin? JoinAt(AstNode branch) => JoinEntry(branch)?.Join;

    private (BranchJoin Join, BranchDisagreement? Disagreement)? JoinEntry(AstNode branch) =>
        _joins.TryGetValue(branch, out var entry)
            ? entry
            : _joinsAt.TryGetValue(SiteKey.Of(branch), out entry) ? entry : null;

    /// <summary>
    /// Each outermost branch below <paramref name="value"/> (the value itself,
    /// or one inside a <c>Some</c>, a list builder or a <c>map</c> callback,
    /// <see cref="ResultFlow.OutermostBranches"/>) whose results have no
    /// common type, with the first result that disagrees with an earlier one.
    /// </summary>
    internal IReadOnlyList<BranchDisagreement> DisagreementsBelow(AstNode value) =>
        [.. ResultFlow.OutermostBranches(value)
            .Select(branch => JoinEntry(branch) is { } entry ? DisagreementAt(branch, entry.Disagreement) : null)
            .OfType<BranchDisagreement>()];

    /// <summary>The instance a construction refused for a sibling pair has
    /// in a join with no slot (§3.3.1, #1473): the one its own fields agree
    /// on, where each parameter with a sibling pair is still the parameter,
    /// and the one its first evidence gives, as its control has.</summary>
    internal (BoundType Agreeing, BoundType FirstEvidence)? RefusedInstance(AstNode construct) =>
        _refusedInstances.TryGetValue(construct, out var instance) ? instance
        : _refusedInstancesAt.TryGetValue(SiteKey.Of(construct), out instance) ? instance : null;

    internal void RecordRefusedInstance(AstNode construct, BoundType agreeing, BoundType firstEvidence)
    {
        _refusedInstances[construct] = (agreeing, firstEvidence);
        _refusedInstancesAt[SiteKey.Of(construct)] = (agreeing, firstEvidence);
    }

    /// <summary>Whether the pass last walked the list literal
    /// <paramref name="list"/> with no slot, so its elements join.</summary>
    internal bool HasNoSlot(AstNode list) => _unslottedLists.Contains(SiteKey.Of(list)) && !IsReadMerge(list);

    /// <summary>Records that a use reads the merge <paramref name="value"/> (a
    /// list literal, <c>if</c>, <c>match</c> or <c>table</c>), the value of a
    /// <c>let</c> that states no type: the read gives it its type, so it has
    /// no join (§3.3.1).</summary>
    internal void RecordReadMerge(AstNode value) => _readMerges.Add(SiteKey.Of(value));

    /// <summary>Whether a use reads the merge <paramref name="value"/>
    /// (<see cref="RecordReadMerge"/>).</summary>
    internal bool IsReadMerge(AstNode value) => _readMerges.Contains(SiteKey.Of(value));

    private readonly HashSet<SiteKey> _readMerges = new();

    internal void RecordListSlot(AstNode list, bool slotted)
    {
        if (slotted) _unslottedLists.Remove(SiteKey.Of(list));
        else _unslottedLists.Add(SiteKey.Of(list));
    }

    private readonly HashSet<SiteKey> _unslottedLists = new();

    private readonly Dictionary<AstNode, (BoundType, BoundType)> _refusedInstances = new(ByReference.Instance);
    private readonly Dictionary<SiteKey, (BoundType, BoundType)> _refusedInstancesAt = new();

    internal void RecordJoin(AstNode branch, BranchJoin join, BranchDisagreement? disagreement)
    {
        _joins[branch] = (join, disagreement);
        _joinsAt[SiteKey.Of(branch)] = (join, disagreement);
        _unjudged.Remove(SiteKey.Of(branch));
    }

    /// <summary>As <see cref="RecordJoin(AstNode, BranchJoin, BranchDisagreement?)"/>,
    /// with the disagreement judged as the results join, where a construction
    /// refused for a sibling pair joins at its agreeing instance, and the one
    /// as they stand (<paramref name="unjudged"/>), which a read merge keeps (§3.3.1).</summary>
    internal void RecordJoin(AstNode branch, BranchJoin join, BranchDisagreement? disagreement, BranchDisagreement? unjudged)
    {
        RecordJoin(branch, join, disagreement);
        _unjudged[SiteKey.Of(branch)] = unjudged;
    }

    private readonly Dictionary<SiteKey, BranchDisagreement?> _unjudged = new();

    /// <summary>The disagreement of a branch's results: as they join, or, for
    /// a branch a use reads, as they stand, since the read gives it its type
    /// and it has no join (§3.3.1).</summary>
    private BranchDisagreement? DisagreementAt(AstNode branch, BranchDisagreement? judged) =>
        IsReadMerge(branch) && _unjudged.TryGetValue(SiteKey.Of(branch), out var unjudged) ? unjudged : judged;

    /// <summary>Forgets the join of a branch the pass walks again at a
    /// slot.</summary>
    internal void ForgetJoin(AstNode branch)
    {
        _joins.Remove(branch);
        _joinsAt.Remove(SiteKey.Of(branch));
        _unjudged.Remove(SiteKey.Of(branch));
    }

    internal void RecordSymbol(AstNode node, Symbol symbol)
    {
        _symbols[node] = symbol;
        _symbolsAt[SiteKey.Of(node)] = symbol;
    }

    /// <summary>What the head of a dotted path that reads a member of a
    /// value resolves to (<c>Marks</c> of <c>Marks.all(…)</c>): a field, a
    /// parameter or another value name, as a bare name there would. Null
    /// where the path's head is no value the table resolved.</summary>
    internal Symbol? PathHeadSymbolOf(QualifiedIdentifierExpr path) =>
        _pathHeadsAt.TryGetValue(SiteKey.Of(path), out var symbol) ? symbol : null;

    internal void RecordPathHead(QualifiedIdentifierExpr path, Symbol head) =>
        _pathHeadsAt[SiteKey.Of(path)] = head;

    /// <summary>The receiver an intrinsic member call reads: <c>List&lt;T&gt;</c>
    /// for <c>xs.map(…)</c>. The emitter spells the element from it.</summary>
    internal BoundType? ReceiverOf(AstNode call) =>
        _receivers.TryGetValue(call, out var receiver)
            ? receiver
            : _receiversAt.TryGetValue(SiteKey.Of(call), out receiver) ? receiver : null;

    internal void RecordReceiver(AstNode call, BoundType receiver)
    {
        _receivers[call] = receiver;
        _receiversAt[SiteKey.Of(call)] = receiver;
    }

    /// <summary>The type of the first <paramref name="parts"/> segments of the
    /// path that starts at <paramref name="at"/>: the receiver of a member
    /// the path reaches on the way (<c>Box.Full.Items</c> in
    /// <c>Box.Full.Items.Head.Value</c>).</summary>
    internal BoundType? PathPrefixTypeOf(SourceLocation at, int parts) =>
        _pathPrefixes.TryGetValue((at, parts), out var type) ? type : null;

    internal void RecordPathPrefix(SourceLocation at, int parts, BoundType type) =>
        _pathPrefixes[(at, parts)] = type;

    /// <summary>The case the first segments of the member path that starts
    /// at <paramref name="at"/> name, and how many segments name it:
    /// <c>L.LColor.Red</c> in <c>L.LColor.Red.Text</c>. Null where no prefix
    /// of the path names a case.</summary>
    internal (int Parts, Symbol.Variant Case)? PathPrefixCaseOf(SourceLocation at) =>
        _pathPrefixCases.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixCase(SourceLocation at, int parts, Symbol.Variant variant) =>
        _pathPrefixCases[at] = (parts, variant);

    /// <summary>The segment of the value path that starts at
    /// <paramref name="at"/> that the case it reads does not carry, where the
    /// binder refused the path for it; null where it did not.</summary>
    internal int? CaseMemberLackOf(SourceLocation at) =>
        _caseMemberLacks.TryGetValue(at, out var member) ? member : null;

    internal void RecordCaseMemberLack(SourceLocation at, int member) =>
        _caseMemberLacks[at] = member;

    /// <summary>Whether the binder reads the node at <paramref name="at"/> as
    /// the rejection a <c>reject</c>, a check or a verify row's <c>rejects</c>
    /// names, which the rejection rules judge.</summary>
    internal bool IsRejectionHead(SourceLocation at) => _rejectionHeads.Contains(at);

    internal void RecordRejectionHead(SourceLocation at) => _rejectionHeads.Add(at);

    /// <summary>The owner that declares the inline rejection the first
    /// segments of the member path at <paramref name="at"/> read through
    /// another owner (<c>Account</c> for <c>Acct.Negative.Text</c>), and how
    /// many segments read it; null where none does.</summary>
    internal (int Parts, BoundTypeIdentity.Declared Owner)? PathPrefixRejectionOf(SourceLocation at) =>
        _pathPrefixRejections.TryGetValue(at, out var prefix) ? prefix : null;

    internal void RecordPathPrefixRejection(SourceLocation at, int parts, BoundTypeIdentity.Declared owner) =>
        _pathPrefixRejections[at] = (parts, owner);

    internal void RecordLambdaParameter(LambdaExpr lambda, BoundType? type)
    {
        _lambdaParameters[(lambda, 0)] = type;
        _lambdaParametersAt[SiteKey.Of(lambda)] = type;
    }

    /// <summary>Reports a hole of <paramref name="root"/>; an error another
    /// rule reports within one of <paramref name="causes"/> is its cause
    /// (<see cref="DiagnosticsBeside"/>);
    /// <paramref name="besideJoins"/>: a slot refusal whose value and slot
    /// types are both known, which no join refusal causes.</summary>
    internal void ReportHole(Diagnostic diagnostic, AstNode root, IReadOnlyList<AstNode> causes, bool besideJoins = false,
        AstNode? branchJoin = null) =>
        _holes.Add((diagnostic, root, causes, besideJoins, branchJoin));

    /// <summary>Drops the holes of one root before it is typed again.</summary>
    internal void RetractHoles(AstNode root) => _holes.RemoveAll(hole => ReferenceEquals(hole.Root, root));

    /// <summary>A node's place in the source: a reader that holds a rewritten
    /// tree (the UFCS rewrite, the <c>self</c> normalization) reaches the
    /// entry through it.
    /// <para>
    /// The rewriter's <c>self.&lt;field&gt;</c> (a bare field read in a
    /// transition arrow or a fact, #744) is the place of the name it
    /// replaces: the typing pass types the name as written, and the emitter
    /// reads the rewritten access, which spans the name. Its <c>self</c> is
    /// synthesized without an end, which no parsed node lacks, so a written
    /// <c>self.Field</c> keeps its own place.
    /// </para>
    /// <para>
    /// The rewriter's write-in of a bare variant's union (<c>Empty</c> as
    /// <c>Box.Empty</c>, <see cref="BareVariants"/>) is the place of the name
    /// it replaces, which the write-in marks
    /// (<see cref="QualifiedIdentifierExpr.QualifiesABareName"/>) and whose
    /// location and end it keeps.
    /// </para>
    /// <para>
    /// A dotted path also keys on its segment count: a path the parser
    /// builds for an expectation (<c>In.S.Length: &gt; 0</c>) has no end, so
    /// it and a reader's prefix of it (<c>In.S</c>) share a place (#1249).
    /// </para>
    /// </summary>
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

    private sealed class LambdaKey : IEqualityComparer<(LambdaExpr Lambda, int Index)>
    {
        public static readonly LambdaKey Instance = new();

        public bool Equals((LambdaExpr Lambda, int Index) x, (LambdaExpr Lambda, int Index) y) =>
            ReferenceEquals(x.Lambda, y.Lambda) && x.Index == y.Index;

        public int GetHashCode((LambdaExpr Lambda, int Index) obj) =>
            RuntimeHelpers.GetHashCode(obj.Lambda) ^ obj.Index;
    }
}
