using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Analysis;

internal static class LandingSites
{
    internal readonly record struct Landing(SyntaxNode Node, CheckedType Type, ParsedModule Declaring)
    {
        public string Module => Declaring.Name;
    }

    public static IReadOnlyList<Landing> InFunction(FunctionDeclarationSyntax fn, ModuleAnalysis analysis)
    {
        var landings = new List<Landing>();
        foreach (var check in fn.Checks)
        {
            landings.AddRange(In(check.Condition, analysis));
            landings.AddRange(In(check.RejectsExpr, analysis));
        }
        landings.AddRange(In(fn.Body, analysis));
        return landings;
    }

    public static IReadOnlyList<(TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)> ConversionLandingsAt(
        SyntaxView node, ModuleAnalysis analysis, BoundFacts? facts = null)
    {
        var typed = facts ?? analysis.Facts;
        if (typed.IsOperand(node) || typed.IsOwnTypeSeed(node) || typed.IsMappedResult(node))
            return [];
        if (LiteralTypedAsAlias(node, analysis, typed) is { } literal)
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
            && StoredContainerAt(node, analysis, typed) is ({ } source, { } target)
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

    public static IReadOnlyList<(TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)> ConversionLandingsAt(
        SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? ConversionLandingsAt(view, analysis) : [];

    private static string? ConstructedContainerName(SyntaxView node) =>
        Binding.ListBuilders.Builds(node) ? "List"
        : node is SomeExpressionSyntax ? "Option"
        : null;

    private static IReadOnlyList<BoundType> CaseLandings(BoundType value, BoundType slot, ModuleAnalysis analysis) =>
        Binding.ConversionLattice.PayloadCase(value, slot, analysis) is { } caseType
        && !ModuleAnalysis.SameType(caseType, value)
        && Binding.ConversionLattice.Spelled(value, caseType, analysis) is { } spelled
            ? spelled.TargetLandings
            : [];

    internal static BoundTypeConversion? LiteralTypedAsAlias(SyntaxView node, ModuleAnalysis analysis, BoundFacts? facts = null)
    {
        var typed = facts ?? analysis.Facts;
        if (node is not (ListExpressionSyntax or NoneExpressionSyntax or SomeExpressionSyntax
                or ConstructExpressionSyntax { Type.Name: "Map" or "Set" or "List" })
            || typed.IsOperand(node)
            || typed.SlotAt(node) is not { } slot
            || typed.TypeOf(node) is not { } type
            || !ModuleAnalysis.SameType(type, slot)
            || analysis.ResolveBaseType(type) is not { AliasHops: > 0 } resolution)
            return null;
        return Binding.ConversionLattice.Spelling(
            new Binding.Conversion.ToAlias(resolution.AliasHops), resolution.Base, type, analysis);
    }

    internal static BoundTypeConversion? LiteralTypedAsAlias(SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? LiteralTypedAsAlias(view, analysis) : null;

    internal static IReadOnlyList<(TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)> StoredContainerLandingsAt(
        SyntaxView node, ModuleAnalysis analysis, BoundFacts? facts = null)
    {
        var found = new List<(TypeAliasDeclarationSyntax, ParsedModule)>();
        if (StoredContainerAt(node, analysis, facts ?? analysis.Facts) is not ({ } source, { } slot))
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

    internal static IReadOnlyList<(TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)> StoredContainerLandingsAt(
        SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? StoredContainerLandingsAt(view, analysis) : [];

    private static (BoundType Source, BoundType Slot)? StoredContainerAt(SyntaxView node, ModuleAnalysis analysis, BoundFacts typed)
    {
        if (node is SomeExpressionSyntax or NoneExpressionSyntax || Binding.ListBuilders.Builds(node)
            || node is ConstructExpressionSyntax { Type: { Name: "Set" } or { Name: "Map" or "List", TypeArgs.Count: 0 } }
            || typed.IsOperand(node) || typed.IsOwnTypeSeed(node)
            || typed.IsMappedResult(node)
            || (typed.SlotAt(node) ?? typed.MisfitSlotAt(node)) is not { } slot
            || typed.TypeOf(node) is not { } source
            || Binding.ResultFlow.ElementCallbackBody(node) is null
               && typed.ResultsAt(node, slot, analysis).Any(result => !ReferenceEquals(result.Node.Node, node.Node)))
            return null;
        return (analysis.UnionOfCase(source) ?? source, slot);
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

    private static List<(TypeAliasDeclarationSyntax, ParsedModule)> Checked(IReadOnlyList<BoundType> landings, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDeclarationSyntax, ParsedModule)>();
        foreach (var landing in landings)
            if (analysis.DeclarationOf(landing) is { Declaration: TypeAliasDeclarationSyntax { Checks.Count: > 0 } alias } declaration)
                found.Add((alias, declaration.Module));
        return found;
    }

    public static IReadOnlyList<(TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)> LandingsAt(
        SyntaxView node, ModuleAnalysis analysis)
    {
        var found = new List<(TypeAliasDeclarationSyntax, ParsedModule)>(ConversionLandingsAt(node, analysis));
        if (AliasCalled(node, analysis) is { } called)
            found.Add(called);
        return found;
    }

    public static IReadOnlyList<(TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)> LandingsAt(
        SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? LandingsAt(view, analysis) : [];

    public static (TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)? AliasCalled(SyntaxView node, ModuleAnalysis analysis) =>
        node is CallExpressionSyntax { Arguments.Count: 1, Target: { } target }
        && analysis.AliasCall(target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDeclarationSyntax { Checks.Count: > 0 } called } declaration
            ? (called, declaration.Module)
            : null;

    public static (TypeAliasDeclarationSyntax Alias, ParsedModule Declaring)? AliasCalled(SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? AliasCalled(view, analysis) : null;

    public static (CheckedType Record, ParsedModule Declaring)? RecordLandingAt(SyntaxView node, ModuleAnalysis analysis)
    {
        var built = node switch
        {
            ConstructExpressionSyntax construct => analysis.Facts.TypeOf(construct),
            WithExpressionSyntax { Base: { } withBase } => analysis.Facts.TypeOf(withBase),
            _ => null,
        };
        return built is not null
            && analysis.DeclarationOf(built) is { } declaration
            && CheckedType.OfRecord(declaration.Declaration) is { } record
                ? (record, declaration.Module)
                : null;
    }

    public static (CheckedType Record, ParsedModule Declaring)? RecordLandingAt(SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? RecordLandingAt(view, analysis) : null;

    internal readonly record struct Rebuilt(BoundWith Value, CheckedType Record, ParsedModule Declaring);

    public static IReadOnlyList<Rebuilt> RebuiltAt(BoundWith with, ModuleAnalysis analysis)
    {
        var baseExpr = HirBinder.Unwrap(with.Base);
        var type = baseExpr.Type ?? (baseExpr.Synthesized ? null : analysis.Facts.TypeOf(baseExpr.Syntax));
        return type is not null
            ? RebuiltBy(with.Updates,
                (name, at, fieldType) => Member(with.Base, name, fieldType, at),
                name => analysis.MemberTypeOf(type, name), analysis)
            : [];
    }

    public static IReadOnlyList<Rebuilt> RebuiltAt(SyntaxView node, BoundModule hir) =>
        node is WithExpressionSyntax with && HirBinder.Unwrap(hir.Bind(with.Node)) is BoundWith boundWith
            ? RebuiltAt(boundWith, hir.Analysis)
            : [];

    public static IReadOnlyList<Rebuilt> RebuiltAt(SyntaxNode node, BoundModule hir) =>
        SyntaxView.Of(node) is { } view ? RebuiltAt(view, hir) : [];

    public static IReadOnlyList<Rebuilt> RebuiltByArrowUpdate(
        SyntaxNode value, BoundRecordDecl host, ISet<string>? hostFields, ModuleAnalysis analysis)
    {
        if (host.Transitions is not { } transitions)
            return [];
        var update = transitions.Entries.Concat(transitions.Handles.SelectMany(group => group.Facts))
            .SelectMany(entry => entry.Arrows)
            .SelectMany(arrow => arrow.Updates)
            .FirstOrDefault(u => ReferenceEquals(u.Value.Syntax, value)
                || ReferenceEquals(HirBinder.Unwrap(u.Value).Syntax, value));
        return update is { Path.Length: > 1 }
            ? RebuiltByArrow([update], host.Fields, analysis,
                name => hostFields is null || hostFields.Contains(name))
            : [];
    }

    public static IReadOnlyList<Rebuilt> RebuiltByArrowUpdate(
        SyntaxView value, BoundRecordDecl host, ISet<string>? hostFields, ModuleAnalysis analysis) =>
        RebuiltByArrowUpdate(value.Node, host, hostFields, analysis);

    public static IReadOnlyList<Rebuilt> RebuiltByArrowUpdate(
        SyntaxNode value, RecordDeclarationSyntax host, ISet<string>? hostFields, BoundModule hir) =>
        hir.Node(host.Node) is BoundRecordDecl record
            ? RebuiltByArrowUpdate(value, record, hostFields, hir.Analysis)
            : [];

    public static IReadOnlyList<Rebuilt> RebuiltByArrow(
        IEnumerable<BoundFieldInit> updates, IReadOnlyList<BoundField> fields, ModuleAnalysis analysis,
        Func<string, bool>? bare = null) =>
        RebuiltBy(updates,
            (name, at, type) => bare is null || bare(name)
                ? new BoundFieldReference(Synthesis.NoSyntax, type, name, new BoundFieldSymbol(name), WrittenWithSelf: false)
                {
                    Synthesized = true,
                    SynthesizedAt = at,
                }
                : new BoundFieldReference(Synthesis.NoSyntax, type, name, new BoundFieldSymbol(name), WrittenWithSelf: true)
                {
                    Synthesized = true,
                    SynthesizedAt = at,
                    SelfObject = new BoundUnresolvedReference(Synthesis.NoSyntax, null, "self")
                    {
                        Synthesized = true,
                        SynthesizedAt = at,
                    },
                },
            name => fields.FirstOrDefault(f => f.Name == name) is { } field ? TryBind(field.Type, analysis) : null,
            analysis);

    private static BoundType? TryBind(BoundTypeRef type, ModuleAnalysis analysis)
    {
        try
        {
            return type.Bind(analysis);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static IReadOnlyList<Rebuilt> RebuiltBy(
        IEnumerable<BoundExpr> assignments,
        Func<string, SourceLocation, BoundType, BoundExpr> readField,
        Func<string, BoundType?> fieldType,
        ModuleAnalysis analysis)
    {
        var found = new List<Rebuilt>();
        foreach (var raw in assignments)
        {
            var assignment = HirBinder.Unwrap(raw);
            var (segments, value) = assignment switch
            {
                BoundFieldInit { Path.Length: > 1 } nested => (
                    nested.Path.Select(name => new BoundPathSegment(Synthesis.NoSyntax, name, null)
                    {
                        Synthesized = true,
                        SynthesizedAt = nested.Location,
                    }).ToList(),
                    nested.Value),
                BoundIndexedFieldUpdate { Segments.Length: > 1 } indexed => (indexed.Segments.ToList(), indexed.Value),
                _ => ((List<BoundPathSegment>?)null, (BoundExpr?)null),
            };
            if (segments is null || value is null || fieldType(segments[0].Field) is not { } type)
                continue;
            Field(readField(segments[0].Field, segments[0].Location, type), type, segments, 0, value, analysis, found);
        }
        return found;
    }

    private static BoundExpr? Field(
        BoundExpr field, BoundType type, List<BoundPathSegment> segments, int at, BoundExpr value,
        ModuleAnalysis analysis, List<Rebuilt> found)
    {
        var segment = segments[at];
        if (at == segments.Count - 1)
            return segment.Index is null ? value : null;
        if (segment.Index is null)
            return Record(field, type, segments, at + 1, value, segment.Location, analysis, found);
        if (ElementOf(type, analysis) is { } element)
            Record(
                new BoundIndex(Synthesis.NoSyntax, element, field, segment.Index)
                {
                    Synthesized = true,
                    SynthesizedAt = segment.Location,
                },
                element, segments, at + 1, value, segment.Location, analysis, found);
        return null;
    }

    private static BoundWith Record(
        BoundExpr record, BoundType type, List<BoundPathSegment> segments, int at, BoundExpr value, SourceLocation location,
        ModuleAnalysis analysis, List<Rebuilt> found)
    {
        var resolved = analysis.ResolveBaseType(type)?.Base ?? type;
        var next = segments[at];
        var set = analysis.MemberTypeOf(resolved, next.Field) is { } nextType
            ? Field(Member(record, next.Field, nextType, next.Location), nextType, segments, at, value, analysis, found)
            : null;
        BoundExpr assignment;
        if (set is not null)
        {
            assignment = new BoundFieldInit(Synthesis.NoSyntax, set.Type, ImmutableArray.Create(next.Field), null, set)
            {
                Synthesized = true,
                SynthesizedAt = location,
            };
        }
        else if (segments.Skip(at).All(segment => segment.Index is null))
        {
            assignment = new BoundFieldInit(
                Synthesis.NoSyntax, value.Type,
                segments.Skip(at).Select(segment => segment.Field).ToImmutableArray(), null, value)
            {
                Synthesized = true,
                SynthesizedAt = location,
            };
        }
        else
        {
            assignment = new BoundIndexedFieldUpdate(
                Synthesis.NoSyntax, value.Type,
                segments.Skip(at).ToImmutableArray(), value)
            {
                Synthesized = true,
                SynthesizedAt = location,
            };
        }
        var built = new BoundWith(Synthesis.NoSyntax, resolved, record, ImmutableArray.Create(assignment))
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
        if (analysis.DeclarationOf(resolved) is { } declaration
            && CheckedType.OfRecord(declaration.Declaration) is { } checkedRecord)
            found.Add(new Rebuilt(built, checkedRecord, declaration.Module));
        return built;
    }

    internal static BoundType? ElementOf(BoundType type, ModuleAnalysis analysis) =>
        analysis.ResolveBaseType(type)?.Base switch
        {
            { Identity: BoundTypeIdentity.BuiltIn { Name: "List" }, TypeArguments.Count: 1 } list => list.TypeArguments[0],
            { Identity: BoundTypeIdentity.BuiltIn { Name: "Map" }, TypeArguments.Count: 2 } map => map.TypeArguments[1],
            _ => null,
        };

    private static BoundExpr Member(BoundExpr receiver, string name, BoundType? type, SourceLocation location)
    {
        var unwrapped = HirBinder.Unwrap(receiver);
        if (unwrapped.WrittenName is { } head)
        {
            return new BoundPath(Synthesis.NoSyntax, type, ImmutableArray.Create(head, name),
                (unwrapped as BoundReference)?.Symbol, null)
            {
                Synthesized = true,
                SynthesizedAt = receiver.Location,
            };
        }
        if (unwrapped.WrittenPath is { } dotted)
        {
            return new BoundPath(Synthesis.NoSyntax, type, [.. dotted, name],
                (unwrapped as BoundPath)?.Head, null)
            {
                Synthesized = true,
                SynthesizedAt = receiver.Location,
            };
        }
        return new BoundMemberAccess(Synthesis.NoSyntax, type, receiver, name,
            new BoundMemberSymbol(receiver.Type, name, null))
        {
            Synthesized = true,
            SynthesizedAt = location,
        };
    }

    public static IReadOnlyList<(CheckedType Type, ParsedModule Declaring)> TypesAt(SyntaxView node, ModuleAnalysis analysis)
    {
        var found = new List<(CheckedType, ParsedModule)>();
        foreach (var (alias, declaring) in LandingsAt(node, analysis))
            found.Add((CheckedType.Of(alias), declaring));
        if (RecordLandingAt(node, analysis) is { } record)
            found.Add(record);
        return found;
    }

    public static IReadOnlyList<(CheckedType Type, ParsedModule Declaring)> TypesAt(SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view ? TypesAt(view, analysis) : [];

    public static IReadOnlyList<Landing> In(SyntaxView? root, ModuleAnalysis analysis, bool includeStoredElements = false)
    {
        var landings = new List<Landing>();
        if (root is null)
            return landings;
        Walk(root);
        return landings;

        void Walk(SyntaxView node)
        {
            if (node is LambdaExpressionSyntax)
                return;
            if (!IsHandledMatch(node, analysis))
                foreach (var (type, declaring) in TypesAt(node, analysis))
                    Add(node.Node, type, declaring);
            if (includeStoredElements)
                foreach (var (alias, declaring) in StoredContainerLandingsAt(node, analysis))
                    Add(node.Node, CheckedType.Of(alias), declaring);
            foreach (var child in Children(node, analysis))
                Walk(child);
        }

        void Add(SyntaxNode node, CheckedType type, ParsedModule declaring)
        {
            if (!landings.Any(l => ReferenceEquals(l.Node, node) && l.Type.Equals(type)))
                landings.Add(new Landing(node, type, declaring));
        }
    }

    public static IReadOnlyList<Landing> In(SyntaxNode? root, ModuleAnalysis analysis, bool includeStoredElements = false) =>
        In(SyntaxView.Of(root), analysis, includeStoredElements);

    public static IEnumerable<SyntaxView> Children(SyntaxView node, ModuleAnalysis analysis)
    {
        var subject = IsHandledMatch(node, analysis) ? ((MatchExpressionSyntax)node).Subject as CallExpressionSyntax : null;
        foreach (var child in SyntaxWalk.EvaluatedChildren(node))
        {
            if (subject is not null && ReferenceEquals(child.Node, subject.Node))
            {
                foreach (var argument in subject.Arguments)
                    yield return argument;
                continue;
            }
            yield return child;
        }
    }

    public static bool IsHandledMatch(SyntaxView node, ModuleAnalysis analysis) =>
        node is MatchExpressionSyntax { IsFold: false, Subject: CallExpressionSyntax subject } && IsHandledAliasCall(subject, analysis);

    public static bool IsHandledMatch(SyntaxNode node, ModuleAnalysis analysis) =>
        SyntaxView.Of(node) is { } view && IsHandledMatch(view, analysis);

    public static bool IsHandledAliasCall(CallExpressionSyntax call, ModuleAnalysis analysis) =>
        call.Arguments.Count == 1
        && call.Target is { } target
        && analysis.AliasCall(target) is { } plan
        && analysis.DeclarationOf(plan.AliasType) is { Declaration: TypeAliasDeclarationSyntax alias } declaration
        && AliasRejectionKinds.HandledOwners(alias, declaration.Module, analysis) is not null;
}
