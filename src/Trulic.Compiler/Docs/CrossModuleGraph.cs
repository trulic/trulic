using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class CrossModuleGraph
{
    internal sealed record ReferenceEdge(
        string Module,
        string Name,
        IReadOnlyList<string> ReferencedBy);

    /// <param name="declaringHir">The typed IR of the module that declares a type the analysis resolves.</param>
    internal static IReadOnlyList<ReferenceEdge> Build(
        IReadOnlyList<BoundModule> modules, Func<BoundTypeDeclaration, BoundModule> declaringHir)
    {
        var edges = new Dictionary<(string Module, string Name), SortedSet<string>>();
        void Add(string definingModule, string name, string referrer)
        {
            if (string.Equals(definingModule, referrer, StringComparison.Ordinal))
                return; // intra-module reference — not cross-module
            var key = (definingModule, name);
            if (!edges.TryGetValue(key, out var referrers))
            {
                referrers = new SortedSet<string>(StringComparer.Ordinal);
                edges[key] = referrers;
            }
            referrers.Add(referrer);
        }

        var unique = modules.GroupBy(m => m.Name, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        foreach (var module in unique.Values)
        {
            var analysis = module.Analysis;
            States? UnionNamed(BoundTypeRef type) =>
                analysis.VisibleTypeHead(type) is { } bound
                && analysis.DeclarationOf(bound) is { Kind: TypeDeclarationKind.Union } declaration
                && declaringHir(declaration) is var declaring
                && declaring.Node(declaration.Declaration) is BoundUnionDecl union
                    ? new States(declaring, union)
                    : null;
            foreach (var written in CollectReferencedTypeNames(module, UnionNamed))
                if (written.HeadIn((written.In ?? module).Analysis) is { } bound) AddBound(bound);
            foreach (var type in module.ReferencedTypes) AddBound(type);
            foreach (var function in module.DeclarationsOf<BoundFunctionDecl>().Where(f => f.Rejects.Length > 0))
                foreach (var channel in function.ChannelsIn(analysis.RejectionDomains).Entries)
                    if (channel.Group is { } owner)
                    {
                        var spelling = channel.Spelling;
                        var dot = spelling.LastIndexOf('.');
                        var head = channel.Member is null ? spelling : dot >= 0 ? spelling[..dot] : owner.Name;
                        if (analysis.VisibleTypeHead(head, channel.Location) is { } bound)
                            AddBound(owner.IsAliasRejection ? bound : analysis.ResolveBaseType(bound)?.Base ?? bound);
                    }
            foreach (var check in module.DeclarationsOf<BoundRecordDecl>().SelectMany(record => record.Checks))
                if (check.DeclaredOwnerIn(analysis) is ({ Owner: { } spelling } form, _)
                    && RejectionForms.WrittenOwner(form, analysis.RejectionScope) is { } owner
                    && analysis.VisibleTypeHead(spelling, check.Rejects.Location) is { } bound)
                    AddBound(owner.IsAliasRejection ? bound : analysis.ResolveBaseType(bound)?.Base ?? bound);
            foreach (var group in Blocks(module).SelectMany(block => block.Handles))
                if (group.ChannelType is { } channel)
                    AddBound(channel);

            void AddBound(BoundType type)
            {
                var identity = type.Identity switch
                {
                    BoundTypeIdentity.Declared declared => declared,
                    BoundTypeIdentity.Case narrowed => new BoundTypeIdentity.Declared(narrowed.ModuleName, narrowed.UnionName),
                    _ => null,
                };
                if (identity is not null && unique.ContainsKey(identity.ModuleName)
                    && BoundTypeOrigins.IsVisible(type)
                    && analysis.DeclarationOf(type with { Identity = identity }) is { } declaration
                    && (identity.ModuleName == module.Name || declaration.IsImportable))
                    Add(identity.ModuleName, identity.Name, module.Name);
                foreach (var argument in type.TypeArguments) AddBound(argument);
            }
        }

        return edges
            .OrderBy(kv => kv.Key.Module, StringComparer.Ordinal)
            .ThenBy(kv => kv.Key.Name, StringComparer.Ordinal)
            .Select(kv => new ReferenceEdge(
                kv.Key.Module,
                kv.Key.Name,
                kv.Value.ToList()))
            .ToList();
    }

    private static IEnumerable<BoundTransitions> Blocks(BoundModule module) =>
        module.Declarations.Select(declaration => declaration switch
        {
            BoundRecordDecl record => record.Transitions,
            BoundUnionDecl union => union.Transitions,
            _ => null,
        }).OfType<BoundTransitions>();

    /// <summary>The union a <c>transitions</c> block moves, with the typed IR of the module that declares it.</summary>
    private sealed record States(BoundModule Module, BoundUnionDecl Union);

    /// <summary>A type a declaration names: written, or a bare name of a declaration it names another way. A type
    /// written in another module is read there.</summary>
    private readonly record struct Written(BoundTypeRef? Type, string? Name, BoundModule? In)
    {
        public BoundType? HeadIn(ModuleAnalysis analysis) =>
            Type is { } type ? analysis.VisibleTypeHead(type) : analysis.VisibleTypeHead(Name!);
    }

    private static IEnumerable<Written> CollectReferencedTypeNames(BoundModule module, Func<BoundTypeRef, States?> unionNamed)
    {
        foreach (var decl in module.Declarations)
        {
            if (decl is BoundUnionDecl union)
            {
                foreach (var typeCase in union.TypeCases)
                    foreach (var n in Names(typeCase)) yield return n;
                if (union.Transitions is { } graph)
                    foreach (var n in CollectFromTransitions(graph.Entries, graph.Handles, new States(module, union), unionNamed)) yield return n;
            }
            switch (decl)
            {
                case BoundTypeAliasDecl t:
                    foreach (var n in Names(t.Base)) yield return n;
                    foreach (var check in t.Checks)
                        if (check.WrittenErrorOwner is { } owner) yield return new Written(null, owner, null);
                    break;
                case BoundTraitDecl tr:
                    foreach (var f in tr.Fields)
                        foreach (var n in Names(f.Type)) yield return n;
                    break;
                case BoundUnionDecl u:
                    foreach (var v in u.Variants)
                        foreach (var f in v.Fields)
                            foreach (var n in Names(f.Type)) yield return n;
                    break;
                case BoundErrorDecl e:
                    foreach (var v in module.EffectiveVariantsOf(e))
                        foreach (var f in v.Fields)
                            foreach (var n in Names(f.Type)) yield return n;
                    break;
                case BoundRecordDecl r:
                    foreach (var n in CollectFromRecord(r, unionNamed))
                        yield return n;
                    break;
                case BoundFunctionDecl f:
                    foreach (var p in f.Parameters)
                        foreach (var n in Names(p.Type)) yield return n;
                    foreach (var n in Names(f.ReturnType)) yield return n;
                    break;
            }
        }
    }

    private static IEnumerable<Written> CollectFromRecord(BoundRecordDecl record, Func<BoundTypeRef, States?> unionNamed)
    {
        foreach (var f in record.Fields)
            foreach (var n in Names(f.Type)) yield return n;
        foreach (var t in record.Traits)
            foreach (var n in Names(t)) yield return n;
        foreach (var b in record.Implementations)
            yield return new Written(null, b.Trait, null);
        var targetField = record.Transitions?.TargetField;
        var states = record.Fields.FirstOrDefault(f => f.Name == targetField) is { } target
            ? unionNamed(target.Type)
            : null;
        foreach (var n in CollectFromTransitions(
                     record.Transitions?.Entries ?? [], record.Transitions?.Handles ?? [], states, unionNamed))
            yield return n;
    }

    private static IEnumerable<Written> CollectFromTransitions(
        IReadOnlyList<BoundTransitionEntry> entries,
        IReadOnlyList<BoundHandlesGroup> handles,
        States? states,
        Func<BoundTypeRef, States?> unionNamed)
    {
        foreach (var entry in entries.Where(e => !e.IsLent))
        {
            foreach (var p in entry.Parameters)
                foreach (var n in Names(p.Type)) yield return n;
            foreach (var n in SourceTypeCases(entry.Arrows, states)) yield return n;
        }
        foreach (var group in handles)
        {
            foreach (var n in Names(group.Union)) yield return n;
            var events = unionNamed(group.Union);
            foreach (var fact in group.Facts)
            {
                if (TypeCaseNamed(events?.Union, fact.Name) is { } typeCase)
                    foreach (var n in Names(typeCase, events!.Module)) yield return n;
                foreach (var n in SourceTypeCases(fact.Arrows, states)) yield return n;
            }
        }
    }

    private static IEnumerable<Written> SourceTypeCases(IReadOnlyList<BoundTransitionArrow> arrows, States? states) =>
        arrows.Where(arrow => !arrow.Inherited)
            .SelectMany(arrow => arrow.Sources)
            .Select(name => TypeCaseNamed(states?.Union, name))
            .OfType<BoundTypeRef>()
            .SelectMany(typeCase => Names(typeCase, states!.Module));

    private static BoundTypeRef? TypeCaseNamed(BoundUnionDecl? union, string name) =>
        union?.TypeCases.FirstOrDefault(t => string.Equals(t.CaseName, name, StringComparison.Ordinal));

    private static IEnumerable<Written> Names(BoundTypeRef type, BoundModule? writtenIn = null) =>
        Flatten(type).Select(name => new Written(name, null, writtenIn));

    private static IEnumerable<BoundTypeRef> Flatten(BoundTypeRef type)
    {
        yield return type;
        foreach (var argument in type.Arguments)
            foreach (var n in Flatten(argument))
                yield return n;
    }
}
