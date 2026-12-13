using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal static class LandingSites
{
    internal readonly record struct Landing(AstNode Node, CheckedType Type, ModuleDecl Declaring)
    {
        public string Module => Declaring.Name;
    }

    public static IReadOnlyList<Landing> InFunction(FunctionDecl fn, ModuleAnalysis analysis)
    {
        var landings = new List<Landing>();
        foreach (var check in fn.Checks)
            landings.AddRange(In(check.Condition, analysis));
        landings.AddRange(In(fn.Body, analysis));
        return landings;
    }

    public static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> ConversionLandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var typed = analysis.Facts;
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
            && (Binding.ConversionLattice.IsStoredContainer(source, analysis) || RebuiltInstance(source, target, analysis))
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

    private static IReadOnlyList<BoundType> CaseLandings(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Binding.ConversionLattice.PayloadCase(value, slot, analysis) is { } caseType
        && !ModuleAnalysis.SameType(caseType, value)
        && Binding.ConversionLattice.Spelled(value, caseType, analysis) is { } spelled
            ? spelled.TargetLandings
            : [];

    internal static BoundTypeConversion? LiteralTypedAsAlias(AstNode node, ModuleAnalysis analysis)
    {
        if (node is not (ListExpr or NoneExpr or SomeExpr or ConstructExpr { Type.Name: "Map" or "Set" or "List" })
            || analysis.Facts.IsOperand(node)
            || analysis.Facts.SlotAt(node) is not { } slot
            || analysis.Facts.TypeOf(node) is not { } type
            || !ModuleAnalysis.SameType(type, slot)
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolution)
            return null;
        return Binding.ConversionLattice.Spelling(
            new Binding.Conversion.ToAlias(resolution.AliasHops), resolution.Base, type, analysis);
    }

    internal static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> StoredContainerLandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>();
        if (StoredContainerAt(node, analysis) is not ({ } source, { } slot))
            return found;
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

    private static (BoundType Source, BoundType Slot)? StoredContainerAt(AstNode node, ModuleAnalysis analysis)
    {
        if (node is SomeExpr or NoneExpr || Binding.ListBuilders.Builds(node)
            || node is ConstructExpr { Type: { Name: "Set" } or { Name: "Map" or "List", TypeArgs.Count: 0 } }
            || analysis.Facts.IsOperand(node) || analysis.Facts.IsOwnTypeSeed(node)
            || analysis.Facts.IsMappedResult(node)
            || (analysis.Facts.SlotAt(node) ?? analysis.Facts.MisfitSlotAt(node)) is not { } slot
            || analysis.Facts.TypeOf(node) is not { } source
            || Binding.ResultFlow.ElementCallbackBody(node) is null
               && analysis.Facts.ResultsAt(node, slot, analysis).Any(result => !ReferenceEquals(result.Node, node)))
            return null;
        return (source, slot);
    }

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

    public static IReadOnlyList<(TypeAliasDecl Alias, ModuleDecl Declaring)> LandingsAt(
        AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDecl, ModuleDecl)>(ConversionLandingsAt(node, analysis));
        if (AliasCalled(node, analysis) is { } called)
            found.Add(called);
        return found;
    }

    public static (TypeAliasDecl Alias, ModuleDecl Declaring)? AliasCalled(AstNode node, ModuleAnalysis analysis) =>
        node is CallExpr { Arguments.Count: 1 } call
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl { Checks.Count: > 0 } called } declaration
            ? (called, declaration.Module)
            : null;

    public static (CheckedType Record, ModuleDecl Declaring)? RecordLandingAt(AstNode node, ModuleAnalysis analysis)
    {
        var built = node switch
        {
            ConstructExpr construct => analysis.Facts.TypeOf(construct),
            WithExpr with => analysis.Facts.TypeOf(with.Base),
            _ => null,
        };
        return built is not null
            && analysis.DeclarationOf(built) is { } declaration
            && CheckedType.OfRecord(declaration.Declaration) is { } record
                ? (record, declaration.Module)
                : null;
    }

    internal readonly record struct Rebuilt(WithExpr Value, CheckedType Record, ModuleDecl Declaring);

    public static IReadOnlyList<Rebuilt> RebuiltAt(AstNode node, ModuleAnalysis analysis) =>
        node is WithExpr with && analysis.Facts.TypeOf(with.Base) is { } type
            ? RebuiltBy(with.Assignments, (name, at) => Member(with.Base, name, at),
                name => analysis.MemberTypeOf(type, name), analysis)
            : [];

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

    private static BoundType? ElementOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments.Count: 1 } list => list.TypeArguments[0],
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 } map => map.TypeArguments[1],
            _ => null,
        };

    private static AstNode Member(AstNode receiver, string name, SourceLocation location) => receiver switch
    {
        IdentifierExpr id => new QualifiedIdentifierExpr([id.Name, name], id.Location),
        QualifiedIdentifierExpr dotted => new QualifiedIdentifierExpr([.. dotted.Parts, name], dotted.Location),
        _ => new MemberAccessExpr(receiver, name, location),
    };

    public static IReadOnlyList<(CheckedType Type, ModuleDecl Declaring)> TypesAt(AstNode node, ModuleAnalysis analysis)
    {
        var found = new List<(CheckedType, ModuleDecl)>();
        foreach (var (alias, declaring) in LandingsAt(node, analysis))
            found.Add((CheckedType.Of(alias), declaring));
        if (RecordLandingAt(node, analysis) is { } record)
            found.Add(record);
        return found;
    }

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

    public static bool IsHandledMatch(AstNode node, ModuleAnalysis analysis) =>
        node is MatchExpr { Subject: CallExpr subject } && IsHandledAliasCall(subject, analysis);

    public static bool IsHandledAliasCall(CallExpr call, ModuleAnalysis analysis) =>
        call.Arguments.Count == 1
        && analysis.AliasCall(call.Target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDecl alias } declaration
        && AliasRejectionKinds.HandledOwners(alias, declaration.Module, analysis) is not null;
}
