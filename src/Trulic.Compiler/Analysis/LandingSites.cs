using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The landings a body makes (#751): every place a value enters an alias
/// slot and runs the alias's checks, read off the typing pass's conversions,
/// plus every explicit alias call, and every record literal or <c>with</c> of
/// a shape or an entity that has checks, which builds the record and runs its
/// checks wherever it stands. A landing is a call that can reject, so the
/// contract obligations count the rejections a landing leaves the function as
/// (<see cref="RejectionChannels.AcceptedAt"/>) exactly as they count a
/// <c>reject</c> statement.
/// <para>
/// Two positions are not landings of the body. A landing inside a lambda runs
/// whenever the lambda does, which may be after the function returns, so it
/// keeps its throw (the emitter does not wrap it either). An alias call that is
/// the subject of a handling-form <c>match</c> hands its rejection to the arms,
/// which handle it.
/// </para>
/// </summary>
internal static class LandingSites
{
    /// <summary>One landing: the node that lands, and the type with checks
    /// it lands at with the module that declares it.</summary>
    internal readonly record struct Landing(AstNode Node, CheckedType Type, ModuleDecl Declaring)
    {
        /// <summary>The name of the module that declares the type.</summary>
        public string Module => Declaring.Name;
    }

    /// <summary>
    /// The landings of <paramref name="fn"/>: those in each <c>check</c>
    /// condition, which run before the body and can reject on the same
    /// clause, then those in the body.
    /// </summary>
    public static IReadOnlyList<Landing> InFunction(FunctionDecl fn, ModuleAnalysis analysis)
    {
        var landings = new List<Landing>();
        foreach (var check in fn.Checks)
            landings.AddRange(In(check.Condition, analysis));
        landings.AddRange(In(fn.Body, analysis));
        return landings;
    }

    /// <summary>
    /// The aliases with a check that <paramref name="node"/> lands at through
    /// the conversion the typing pass records for it, each with the module
    /// that declares it, and, for a stored container the table converts
    /// nowhere because only its elements differ, the aliases over the
    /// container that the emitter builds it as (<see cref="ContainerAliasLandings"/>),
    /// as for a stored instance of a generic declaration rebuilt at another
    /// instance of it (§3.9). Empty where the node converts to no alias. The one
    /// reading of "this value enters an alias slot": the obligations, the
    /// emitter and the Z3 tier all ask here.
    /// </summary>
    public static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> ConversionLandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var typed = analysis.Typed;
        if (typed.IsOperand(node) || typed.IsOwnTypeSeed(node) || typed.IsMappedResult(node))
            return [];
        if (LiteralTypedAsAlias(node, analysis) is { } literal)
            return Checked(literal.TargetLandings, analysis);
        // A builder's receiver may branch, and `Some(...)` lands its own payload; only the completed container enters the outer alias.
        if (ConstructedContainerName(node) is { } container
            && typed.SlotAt(node) is null
            && typed.MisfitSlotAt(node) is { } builderSlot
            && typed.TypeOf(node) is { } builderType
            && !ModuleAnalysis.SameType(builderType, builderSlot)
            && analysis.ResolveBaseType(builderType)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var fromName }
            && analysis.ResolveBaseType(builderSlot)?.Base.Identity is BoundTypeIdentity.BuiltIn { Name: var toName }
            && string.Equals(fromName, container, StringComparison.Ordinal)
            && string.Equals(toName, container, StringComparison.Ordinal)
            && Binding.ConversionLattice.ConstructedLands(builderType, builderSlot, analysis))
            return Checked(ContainerAliasLandings(builderType, builderSlot, analysis), analysis);
        if (typed.SlotAt(node) is null
            && StoredContainerAt(node, analysis) is ({ } source, { } target)
            && (Binding.ExpressionTypes.IsStoredContainer(source, analysis) || RebuiltInstance(source, target, analysis))
            && Binding.ConversionLattice.StoredLands(source, target, analysis))
            return Checked(ContainerAliasLandings(source, target, analysis), analysis);
        if (!typed.HasConversionEntry(node)
            || typed.SlotAt(node) is not { } slot
            || typed.TypeOf(node) is not { } type
            || ModuleAnalysis.SameType(type, slot))
            return [];
        if (CaseLandings(type, slot, analysis) is { Count: > 0 } entered)
            return Checked(entered, analysis);
        if (Binding.ConversionLattice.Spelling(typed.ConversionAt(node), type, slot, analysis)
                is not { TargetLandings.Count: > 0 } conversion)
            return [];
        return Checked(conversion.TargetLandings, analysis);
    }

    private static string? ConstructedContainerName(AstNode node) =>
        Binding.ListBuilders.Builds(node) ? "List"
        : node is SomeExpr ? "Option"
        : null;

    /// <summary>
    /// The aliases a value enters on its way into the case of a union it
    /// fills as a whole value (<see cref="Binding.ConversionLattice.PayloadCase"/>):
    /// an <c>Integer</c> at <c>union Pick(Qty, String)</c> lands at <c>Qty</c>,
    /// whose checks run inside the union's constructor, as the emitter
    /// writes it. Empty where the value is the case's own type or reaches
    /// it by reading down its alias chain.
    /// </summary>
    private static IReadOnlyList<BoundType> CaseLandings(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Binding.ConversionLattice.PayloadCase(value, slot, analysis) is { } caseType
        && !ModuleAnalysis.SameType(caseType, value)
        && Binding.ConversionLattice.Spelled(value, caseType, analysis) is { } spelled
            ? spelled.TargetLandings
            : [];

    /// <summary>
    /// A literal the slot types as an alias itself (#751): <c>[]</c>,
    /// <c>None</c>, <c>Some(…)</c>, a list literal or an empty map at an alias
    /// over a container takes the slot's type, so it converts nothing, and the
    /// host still builds the alias from it, running every check up the chain.
    /// It lands at each alias of the chain as a conversion from the base
    /// would, innermost first. Null for any other node, and for a literal in
    /// a comparison, which takes the other operand's type and builds no
    /// alias value.
    /// </summary>
    internal static BoundTypeConversion? LiteralTypedAsAlias(AstNode node, ModuleAnalysis analysis)
    {
        if (node is not (ListExpr or NoneExpr or SomeExpr or ConstructExpr { Type.Name: "Map" or "Set" or "List" })
            || analysis.Typed.IsOperand(node)
            || analysis.Typed.SlotAt(node) is not { } slot
            || analysis.Typed.TypeOf(node) is not { } type
            || !ModuleAnalysis.SameType(type, slot)
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolution)
            return null;
        return Binding.ConversionLattice.Spelling(
            new Binding.Conversion.ToAlias(resolution.AliasHops), resolution.Base, type, analysis);
    }

    /// <summary>
    /// The aliases with a check that an element of the stored container
    /// <paramref name="node"/> lands at, converted one by one as the emitter
    /// converts it (#1216): an element, a payload, a key or a value that
    /// enters an alias, at any depth, an alias over a container among them.
    /// The container's own alias is a landing of the whole value
    /// (<see cref="ConversionLandingsAt"/>).
    /// </summary>
    internal static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> StoredContainerLandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>();
        if (StoredContainerAt(node, analysis) is not ({ } source, { } slot))
            return found;
        // A pair met again at the same depth kind is a recursive alias: its
        // landings are found. The root and an element are kept apart, since
        // only an element collects the target's check (q10).
        var visited = new HashSet<string>(StringComparer.Ordinal);
        Visit(source, slot, false);
        return found.Distinct().ToList();

        void Visit(BoundType value, BoundType target, bool element)
        {
            if (ModuleAnalysis.SameType(value, target)
                || !visited.Add((element ? "element " : "root ") + Binding.ConversionLattice.Key(value)
                    + " at " + Binding.ConversionLattice.Key(target)))
                return;
            if (element)
                found.AddRange(Checked(
                    CaseLandings(value, target, analysis) is { Count: > 0 } entered
                        ? entered
                        : Binding.ConversionLattice.Spelled(value, target, analysis)?.TargetLandings
                            ?? ContainerAliasLandings(value, target, analysis),
                    analysis));
            if (analysis.ResolveBaseType(value)?.Base is not { } from
                || analysis.ResolveBaseType(target)?.Base is not { } to
                || !Binding.ConversionLattice.IsStoredContainer(from)
                || from.Identity != to.Identity || from.TypeArguments.Count != to.TypeArguments.Count)
                return;
            for (var i = 0; i < from.TypeArguments.Count; i++)
                Visit(from.TypeArguments[i], to.TypeArguments[i], true);
        }
    }

    /// <summary>A stored value at its slot, with its type and the slot's:
    /// null for a builder, a <c>Some</c>, a <c>None</c> or a branch, which land
    /// their parts at the slot themselves. Written Map/List type arguments
    /// keep their own entry slots and require the stored conversion instead.
    /// Also null for an operand, for a fold seed
    /// that accumulates at its own type, and for a <c>map</c> callback's result
    /// the emitter leaves as it is, converting the list the call returns.</summary>
    private static (BoundType Source, BoundType Slot)? StoredContainerAt(AstNode node, ModuleAnalysis analysis)
    {
        if (node is SomeExpr or NoneExpr || Binding.ListBuilders.Builds(node)
            || node is ConstructExpr { Type: { Name: "Set" } or { Name: "Map" or "List", TypeArgs.Count: 0 } }
            || analysis.Typed.IsOperand(node) || analysis.Typed.IsOwnTypeSeed(node)
            || analysis.Typed.IsMappedResult(node)
            || (analysis.Typed.SlotAt(node) ?? analysis.Typed.MisfitSlotAt(node)) is not { } slot
            || analysis.Typed.TypeOf(node) is not { } source
            // A `map` call is converted whole, however its callback branches:
            // the emitter writes the callback's results as they are.
            || Binding.ResultFlow.ElementCallbackBody(node) is null
               && analysis.Typed.ResultsAt(node, slot, analysis).Any(result => !ReferenceEquals(result.Node, node)))
            return null;
        return (source, slot);
    }

    /// <summary>
    /// The aliases a stored container of <paramref name="value"/> enters at
    /// <paramref name="target"/> when the two are one kind of container that
    /// differ below their aliases: the value reads down to its container, and
    /// the converted container lands back up through each alias of the
    /// target's chain, innermost first, as the emitter's
    /// <c>LandUpThePath</c> writes it. A stored instance of a generic
    /// declaration rebuilt at another instance of it lands so too
    /// (<c>Box&lt;Free&gt;</c> at <c>type GoodBox: Box&lt;Integer&gt;</c>).
    /// Empty for any other pair.
    /// </summary>
    private static List<BoundType> ContainerAliasLandings(BoundType value, BoundType target, ModuleAnalysis analysis)
    {
        var landings = new List<BoundType>();
        if (analysis.ResolveBaseType(value)?.Base is not { } from
            || analysis.ResolveBaseType(target) is not { AliasHops: > 0 } to
            || !Binding.ConversionLattice.IsStoredContainer(from)
               && !Binding.ConversionLattice.IsGenericInstancePair(from, to.Base, analysis)
            || from.Identity != to.Base.Identity || from.TypeArguments.Count != to.Base.TypeArguments.Count)
            return landings;
        for (var i = to.AliasHops - 1; i >= 0; i--)
            landings.Add(to.AliasPath[i]);
        return landings;
    }

    /// <summary>Whether a stored value is an instance of a generic declaration
    /// that is rebuilt at another instance of it, each read through its
    /// aliases: the emitter writes it as a stored container's conversion.</summary>
    private static bool RebuiltInstance(BoundType source, BoundType target, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(source)?.Base is { } from
        && analysis.ResolveBaseType(target)?.Base is { } to
        && !ModuleAnalysis.SameType(from, to)
        && Binding.ConversionLattice.IsGenericInstancePair(from, to, analysis);

    private static List<(TypeAliasDecl, ModuleDecl)> Checked(IReadOnlyList<BoundType> landings, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>();
        foreach (var landing in landings)
            if (analysis.DeclarationOf(landing) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } alias } declaration)
                found.Add((alias, declaration.Module));
        return found;
    }

    /// <summary>
    /// Every alias with a check that <paramref name="node"/> lands at: through
    /// its conversion, and as an explicit alias call, whose argument's value
    /// the call is. The node-level reading <see cref="In"/> walks with.
    /// </summary>
    public static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> LandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>(ConversionLandingsAt(node, analysis));
        if (AliasCalled(node, analysis) is { } called)
            found.Add(called);
        return found;
    }

    /// <summary>The alias an explicit alias call <c>WireId(i)</c> lands its
    /// argument at, when that alias has a check; null for any other node.</summary>
    public static (TypeAliasDecl Alias, ModuleDecl Declaring)? AliasCalled(AstNode node, ModuleAnalysis analysis) =>
        node is CallExpr { Arguments.Count: 1 } call
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } called } declaration
            ? (called, declaration.Module)
            : null;

    /// <summary>
    /// The shape or the entity with checks that <paramref name="node"/>
    /// builds, with the module that declares it: a record literal, and a
    /// <c>with</c>, which builds a new record from its base and re-runs every
    /// check. Null for any other node. A record is built wherever its literal
    /// stands, so one in a comparison lands too.
    /// </summary>
    public static (CheckedType Record, ModuleDecl Declaring)? RecordLandingAt(AstNode node, ModuleAnalysis analysis)
    {
        var built = node switch
        {
            ConstructExpr { OptionAliasWrap: false } construct => analysis.Typed.TypeOf(construct),
            WithExpr with => analysis.Typed.TypeOf(with.Base),
            _ => null,
        };
        return built is not null
            && analysis.DeclarationOf(built) is { } declaration
            && CheckedType.OfRecord(declaration.Declaration) is { } record
                ? (record, declaration.Module)
                : null;
    }

    /// <summary>
    /// One record a <c>with</c>'s nested or indexed path rebuilds (Codex round
    /// 3 on #1286): <c>p with { Home.City: c }</c> rebuilds <c>p.Home</c>, and
    /// <c>l with { Items[0].Balance: n }</c> rebuilds <c>l.Items[0]</c>.
    /// <paramref name="Value"/> is that record as a <c>with</c> of its own
    /// over the one field the path sets in it (<c>p.Home with { City: c }</c>),
    /// a deeper record the path rebuilds being that field's value, and an
    /// item an index updates under it an indexed path; it stands at the path
    /// segment that names the record. The emitted <c>with</c> re-runs the
    /// record's checks there and keeps the throw: the function's clause does
    /// not reach a record built inside another.
    /// </summary>
    internal readonly record struct Rebuilt(WithExpr Value, CheckedType Record, ModuleDecl Declaring);

    /// <summary>The records with checks the nested and indexed paths of the
    /// <c>with</c> <paramref name="node"/> rebuilds, outer record or not.
    /// Empty for any other node.</summary>
    public static IReadOnlyList<Rebuilt> RebuiltAt(AstNode node, ModuleAnalysis analysis) =>
        node is WithExpr with && analysis.Typed.TypeOf(with.Base) is { } type
            ? RebuiltBy(with.Assignments, (name, at) => Member(with.Base, name, at),
                name => analysis.MemberTypeOf(type, name), analysis)
            : [];

    /// <summary>
    /// The records with checks a transition arrow's update rebuilds through a
    /// nested path (<c>with { Home.City: city }</c> rebuilds <c>Home</c>),
    /// where <paramref name="value"/> is the value of one of the updates of
    /// an arrow of <paramref name="host"/>: the arrow reads the record's fields
    /// bare, at the types the host declares. A field a name of the arrow
    /// shadows (one <paramref name="hostFields"/> does not hold) is read off
    /// <c>self</c>, which no arrow binds, so the proof does not read it as
    /// the name that shadows it. Empty for any other node.
    /// </summary>
    public static IReadOnlyList<Rebuilt> RebuiltByArrowUpdate(
        AstNode value, AstNode host, ISet<string>? hostFields, ModuleAnalysis analysis)
    {
        var (fields, transitions) = host switch
        {
            ShapeDecl shape => (shape.Fields, shape.Transitions),
            EntityDecl entity => (entity.Fields, entity.Transitions),
            _ => ((IReadOnlyList<FieldDecl>?)null, (TransitionsBlock?)null),
        };
        if (fields is null || transitions is null)
            return [];
        var update = transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts))
            .SelectMany(entry => entry.Arrows)
            .SelectMany(arrow => arrow.WithUpdates)
            .FirstOrDefault(u => ReferenceEquals(u.Value, value));
        return update is { Path.Count: > 1 }
            ? RebuiltByArrow([update], fields, analysis,
                name => hostFields is null || hostFields.Contains(name))
            : [];
    }

    /// <summary>The records with checks an arrow's <paramref name="updates"/>
    /// rebuild through a nested path, over a record of
    /// <paramref name="fields"/> read bare where <paramref name="bare"/>
    /// holds, and off <c>self</c> elsewhere.</summary>
    public static IReadOnlyList<Rebuilt> RebuiltByArrow(
        IEnumerable<FieldAssignment> updates, IReadOnlyList<FieldDecl> fields, ModuleAnalysis analysis,
        Func<string, bool>? bare = null) =>
        RebuiltBy(updates,
            (name, at) => bare is null || bare(name)
                ? new IdentifierExpr(name, at)
                : new MemberAccessExpr(new IdentifierExpr("self", at), name, at),
            name => fields.FirstOrDefault(f => f.Name == name) is { } field ? TryBind(field.Type, analysis) : null,
            analysis);

    private static BoundType? TryBind(TypeRef type, ModuleAnalysis analysis)
    {
        try
        {
            return analysis.BindType(type);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The records with checks <paramref name="assignments"/>
    /// rebuild through a nested or an indexed path, over a record whose field
    /// <c>name</c> reads as <paramref name="readField"/> gives it, at the type
    /// <paramref name="fieldType"/> gives it. An arrow reads its record's
    /// fields bare.</summary>
    public static IReadOnlyList<Rebuilt> RebuiltBy(
        IEnumerable<AstNode> assignments,
        Func<string, SourceLocation, AstNode> readField,
        Func<string, BoundType?> fieldType,
        ModuleAnalysis analysis)
    {
        var found = new List<Rebuilt>();
        foreach (var assignment in assignments)
        {
            var (segments, value) = assignment switch
            {
                FieldAssignment { Path.Count: > 1 } nested => (
                    nested.Path.Select(name => new PathSegment(name, null, nested.Location)).ToList(), nested.Value),
                IndexedFieldAssignment { Segments.Count: > 1 } indexed => (indexed.Segments.ToList(), indexed.Value),
                _ => ((List<PathSegment>?)null, (AstNode?)null),
            };
            if (segments is null || value is null || fieldType(segments[0].FieldName) is not { } type)
                continue;
            Field(readField(segments[0].FieldName, segments[0].Location), type, segments, 0, value, analysis, found);
        }
        return found;
    }

    /// <summary>The value the path from <paramref name="at"/> gives the
    /// field <c>segments[at]</c> names, read as <paramref name="field"/> at
    /// <paramref name="type"/>, adding each record with checks it rebuilds;
    /// null where the field is a collection an index updates, which no
    /// expression spells.</summary>
    private static AstNode? Field(
        AstNode field, BoundType type, List<PathSegment> segments, int at, AstNode value,
        ModuleAnalysis analysis, List<Rebuilt> found)
    {
        var segment = segments[at];
        if (at == segments.Count - 1)
            return segment.Index is null ? value : null;
        if (segment.Index is null)
            return Record(field, type, segments, at + 1, value, segment.Location, analysis, found);
        if (ElementOf(type, analysis) is { } element)
            Record(new IndexExpr(field, segment.Index, segment.Location), element, segments, at + 1, value,
                segment.Location, analysis, found);
        return null;
    }

    /// <summary>The record <paramref name="record"/> rebuilt with the field
    /// <c>segments[at]</c> names set by the rest of the path.</summary>
    private static WithExpr Record(
        AstNode record, BoundType type, List<PathSegment> segments, int at, AstNode value, SourceLocation location,
        ModuleAnalysis analysis, List<Rebuilt> found)
    {
        var resolved = analysis.ResolveBaseType(type)?.Base ?? type;
        var next = segments[at];
        var set = analysis.MemberTypeOf(resolved, next.FieldName) is { } nextType
            ? Field(Member(record, next.FieldName, next.Location), nextType, segments, at, value, analysis, found)
            : null;
        AstNode assignment;
        if (set is not null)
            assignment = new FieldAssignment([next.FieldName], set, location);
        else if (segments.Skip(at).All(segment => segment.Index is null))
            assignment = new FieldAssignment(segments.Skip(at).Select(segment => segment.FieldName).ToList(), value, location);
        else
            assignment = new IndexedFieldAssignment(segments.Skip(at).ToList(), value, location);
        var built = new WithExpr(record, [assignment], location);
        if (analysis.DeclarationOf(resolved) is { } declaration
            && CheckedType.OfRecord(declaration.Declaration) is { } checkedRecord)
            found.Add(new Rebuilt(built, checkedRecord, declaration.Module));
        return built;
    }

    /// <summary>The item type of a list, or the value type of a map, an index
    /// reads; null for any other type.</summary>
    private static BoundType? ElementOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments.Count: 1 } list => list.TypeArguments[0],
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 } map => map.TypeArguments[1],
            _ => null,
        };

    /// <summary><paramref name="receiver"/>'s field <paramref name="name"/>,
    /// spelled as a landing's bindings spell a field a <c>with</c> keeps.</summary>
    private static AstNode Member(AstNode receiver, string name, SourceLocation location) => receiver switch
    {
        IdentifierExpr id => new QualifiedIdentifierExpr([id.Name, name], id.Location),
        QualifiedIdentifierExpr dotted => new QualifiedIdentifierExpr([.. dotted.Parts, name], dotted.Location),
        _ => new MemberAccessExpr(receiver, name, location),
    };

    /// <summary>Every type with checks <paramref name="node"/> lands at: each
    /// alias (<see cref="LandingsAt"/>) and the record it builds
    /// (<see cref="RecordLandingAt"/>).</summary>
    public static IReadOnlyList<(CheckedType Type, ModuleDecl Declaring)> TypesAt(AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(CheckedType, ModuleDecl)>();
        foreach (var (alias, declaring) in LandingsAt(node, analysis))
            found.Add((CheckedType.Of(alias), declaring));
        if (RecordLandingAt(node, analysis) is { } record)
            found.Add(record);
        return found;
    }

    /// <summary>The landings under <paramref name="root"/> at a type with a
    /// check, in source order. Include stored element checks when judging
    /// whether evaluation can move, even if a check throws outside the channel.</summary>
    public static IReadOnlyList<Landing> In(AstNode? root, ModuleAnalysis analysis, bool includeStoredElements = false)
    {
        var landings = new List<Landing>();
        if (root is null)
            return landings;
        Walk(root);
        return landings;

        void Walk(AstNode node)
        {
            if (node is LambdaExpr)
                return;
            if (!IsHandledMatch(node, analysis))
                foreach (var (type, declaring) in TypesAt(node, analysis))
                    Add(node, type, declaring);
            if (includeStoredElements)
                foreach (var (alias, declaring) in StoredContainerLandingsAt(node, analysis))
                    Add(node, CheckedType.Of(alias), declaring);
            foreach (var child in Children(node, analysis))
                Walk(child);
        }

        void Add(AstNode node, CheckedType type, ModuleDecl declaring)
        {
            if (!landings.Any(l => ReferenceEquals(l.Node, node) && l.Type.Equals(type)))
                landings.Add(new Landing(node, type, declaring));
        }
    }

    /// <summary>
    /// The children a landing walk descends into: the evaluated ones
    /// (<see cref="AstWalk.EvaluatedChildren"/>), so a pattern, which binds and
    /// builds no value, is never read as a landing. Under a handling-form
    /// <c>match</c> the subject call is replaced by its argument: the call
    /// hands its rejection to the arms and does not land, while its argument
    /// is ordinary code. <see cref="In"/> and the constant judge
    /// (<see cref="LandingConstantJudge"/>) both walk with it.
    /// </summary>
    public static IEnumerable<AstNode> Children(AstNode node, ModuleAnalysis analysis)
    {
        var subject = IsHandledMatch(node, analysis) ? ((MatchExpr)node).Subject as CallExpr : null;
        foreach (var child in AstWalk.EvaluatedChildren(node))
        {
            if (subject is not null && ReferenceEquals(child, subject))
            {
                foreach (var argument in subject.Arguments)
                    yield return argument;
                continue;
            }
            yield return child;
        }
    }

    /// <summary>Whether <paramref name="node"/> is a handling-form
    /// <c>match</c>: one whose subject is an alias call the rewriter reads as
    /// handled (<see cref="IsHandledAliasCall"/>). Such a match is not itself
    /// read as a landing by the walks.</summary>
    public static bool IsHandledMatch(AstNode node, ModuleAnalysis analysis) =>
        node is MatchExpr { Subject: CallExpr subject } && IsHandledAliasCall(subject, analysis);

    /// <summary>
    /// Whether <paramref name="call"/>, a <c>match</c> subject, is an alias
    /// call the rewriter reads as the handling form: an alias whose checks
    /// each name a rejection, of one owner or of several
    /// (<see cref="AliasRejectionKinds.HandledOwners"/>).
    /// </summary>
    public static bool IsHandledAliasCall(CallExpr call, ModuleAnalysis analysis) =>
        call.Arguments.Count == 1
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl alias } declaration
        && AliasRejectionKinds.HandledOwners(alias, declaration.Module, analysis) is not null;
}
