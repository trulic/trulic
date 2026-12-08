using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

internal static class CrossModuleGraph
{
    internal sealed record ReferenceEdge(
        string Module,
        string Name,
        IReadOnlyList<string> ReferencedBy);

    internal static IReadOnlyList<ReferenceEdge> Build(IReadOnlyList<ModuleDecl> modules)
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

        var scope = VariantDomains.InjectionScope.Build(modules);

        var unique = modules.GroupBy(m => m.Name, StringComparer.Ordinal).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single(), StringComparer.Ordinal);
        var analyses = new Dictionary<string, ModuleAnalysis>(StringComparer.Ordinal);
        ModuleAnalysis Analysis(ModuleDecl module) => analyses.TryGetValue(module.Name, out var known) ? known
            : analyses[module.Name] = ModuleAnalysis.Build(module, modules);
        foreach (var module in unique.Values)
        {
            var analysis = Analysis(module);
            (ModuleDecl Module, UnionDecl Union)? UnionNamed(TypeRef type)
            {
                var bound = analysis.VisibleTypeHead(type);
                return bound is not null && analysis.DeclarationOf(bound) is { Declaration: UnionDecl union } declaration
                    ? (declaration.Module, union) : null;
            }
            foreach (var written in CollectReferencedTypeNames(module, scope, UnionNamed))
                if (Analysis(written.In ?? module).VisibleTypeHead(written.Type) is { } bound) AddBound(bound);
            foreach (var type in analysis.Typed.ReferencedTypes) AddBound(type);
            foreach (var function in module.Declarations.OfType<FunctionDecl>().Where(f => f.Rejects is not null))
                foreach (var channel in RejectionChannels.Of(function, analysis.RejectionDomains).Entries)
                    if (channel.Group is { } owner)
                    {
                        var spelling = channel.Written.Name;
                        var dot = spelling.LastIndexOf('.');
                        var head = channel.Member is null ? spelling : dot >= 0 ? spelling[..dot] : owner.Name;
                        if (analysis.VisibleTypeHead(TypeRef.Simple(head, channel.Written.Location)) is { } bound)
                            AddBound(owner.IsAliasRejection ? bound : analysis.ResolveBaseType(bound)?.Base ?? bound);
                    }
            foreach (var check in module.Declarations.SelectMany(RecordChecks))
                if (RejectionForms.DeclaredOwner(check, analysis) is ({ Owner: { } spelling } form, _)
                    && RejectionForms.WrittenOwner(form, analysis.RejectionScope) is { } owner
                    && analysis.VisibleTypeHead(TypeRef.Simple(spelling, check.RejectsExpr.Location)) is { } bound)
                    AddBound(owner.IsAliasRejection ? bound : analysis.ResolveBaseType(bound)?.Base ?? bound);
            foreach (var group in TransitionRejections.BlocksOf(module).SelectMany(block => block.Handles))
                if (TransitionRejections.FactChannelPayload(group, analysis.Typed) is { } payload)
                {
                    var bound = TransitionRejections.ReadsAValue(payload, analysis.Typed) ? analysis.Typed.TypeOf(payload)
                        : RejectionForms.Resolve(payload) is { Owner: { } owner } form
                            && RejectionForms.WrittenOwner(form, analysis.RejectionScope) is not null
                            ? analysis.VisibleTypeHead(TypeRef.Simple(owner, payload.Location)) : null;
                    if (bound is not null && TransitionRejections.FactError(group, analysis) is not null)
                        AddBound(analysis.ResolveBaseType(bound)?.Base ?? bound);
                }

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
                    && (identity.ModuleName == module.Name || VisibilityRules.IsImportable(declaration.Declaration)))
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

    private static IReadOnlyList<CheckClause> RecordChecks(AstNode declaration) => declaration switch
    {
        ShapeDecl shape => shape.Checks,
        EntityDecl entity => entity.Checks,
        _ => [],
    };

    private readonly record struct Written(TypeRef Type, ModuleDecl? In);
    private static IEnumerable<Written> CollectReferencedTypeNames(
        ModuleDecl module, VariantDomains.InjectionScope scope, Func<TypeRef, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
    {
        foreach (var decl in module.Declarations)
        {
            if (decl is UnionDecl union)
            {
                foreach (var typeCase in union.TypeCases)
                    foreach (var n in Names(typeCase)) yield return n;
                if (union.Transitions is { } graph)
                    foreach (var n in CollectFromTransitions(graph.Entries, graph.Handles, (module, union), unionNamed)) yield return n;
            }
            switch (decl)
            {
                case TypeAliasDecl t:
                    foreach (var n in FlattenTypeRef(t.BaseType)) yield return new Written(n, null);
                    foreach (var check in t.Checks)
                        if (RejectedErrorOwner(check.RejectsExpr) is { } owner) yield return new Written(TypeRef.Simple(owner), null);
                    break;
                case TraitDecl tr:
                    foreach (var f in tr.Fields)
                        foreach (var n in Names(f.Type)) yield return n;
                    break;
                case UnionDecl or ErrorDecl
                    when VariantDomains.DomainOf(module.Name, decl, scope) is { } domain:
                    foreach (var v in domain.EffectiveVariants)
                        foreach (var f in v.Fields)
                            foreach (var n in Names(f.Type)) yield return n;
                    break;
                case ShapeDecl s:
                    foreach (var n in CollectFromShapeOrEntity(s.Fields, s.TraitImpls, s.ImplementBlocks,
                                 s.Transitions?.Entries ?? [], s.Transitions?.Handles ?? [], s.Transitions?.TargetField, unionNamed))
                        yield return n;
                    break;
                case EntityDecl en:
                    foreach (var n in CollectFromShapeOrEntity(en.Fields, en.TraitImpls, en.ImplementBlocks,
                                 en.Transitions?.Entries ?? [], en.Transitions?.Handles ?? [], en.Transitions?.TargetField, unionNamed))
                        yield return n;
                    break;
                case FunctionDecl f:
                    foreach (var p in f.Params)
                        foreach (var n in Names(p.Type)) yield return n;
                    foreach (var n in Names(f.ReturnType)) yield return n;
                    break;
            }
        }
    }

    private static IEnumerable<Written> CollectFromShapeOrEntity(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ImplementBlock> implementBlocks,
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        string? targetField,
        Func<TypeRef, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
    {
        foreach (var f in fields)
            foreach (var n in Names(f.Type)) yield return n;
        foreach (var t in traitImpls)
            foreach (var n in Names(t)) yield return n;
        foreach (var b in implementBlocks)
            yield return new Written(TypeRef.Simple(b.TraitName), null);
        var states = fields.FirstOrDefault(f => f.Name == targetField) is { } target
            ? unionNamed(target.Type)
            : null;
        foreach (var n in CollectFromTransitions(entries, handles, states, unionNamed))
            yield return n;
    }

    private static IEnumerable<Written> CollectFromTransitions(
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        (ModuleDecl Module, UnionDecl Union)? states,
        Func<TypeRef, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
    {
        foreach (var entry in entries.Where(e => e.LentFrom is null))
        {
            foreach (var p in entry.Params)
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
                    foreach (var n in Names(typeCase, events!.Value.Module)) yield return n;
                foreach (var n in SourceTypeCases(fact.Arrows, states)) yield return n;
            }
        }
    }

    private static IEnumerable<Written> SourceTypeCases(
        IReadOnlyList<TransitionArrow> arrows, (ModuleDecl Module, UnionDecl Union)? states) =>
        arrows.Where(arrow => !arrow.Inherited)
            .SelectMany(arrow => arrow.SourceVariants)
            .Select(name => TypeCaseNamed(states?.Union, name))
            .OfType<TypeRef>()
            .SelectMany(typeCase => Names(typeCase, states!.Value.Module));

    private static TypeRef? TypeCaseNamed(UnionDecl? union, string name) =>
        union?.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), name, StringComparison.Ordinal));

    private static string? RejectedErrorOwner(AstNode rejects) => rejects switch
    {
        CallExpr call => RejectedErrorOwner(call.Target),
        ConstructExpr ctor => RejectedErrorOwner(new QualifiedIdentifierExpr(ctor.Type.Name.Split('.'), ctor.Location)),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[^2],
        _ => null,
    };

    private static IEnumerable<Written> Names(TypeRef type, ModuleDecl? writtenIn = null) =>
        FlattenTypeRef(type).Select(name => new Written(name, writtenIn));

    private static IEnumerable<TypeRef> FlattenTypeRef(TypeRef type)
    {
        yield return type;
        foreach (var arg in type.TypeArgs)
            foreach (var n in FlattenTypeRef(arg))
                yield return n;
    }
}
