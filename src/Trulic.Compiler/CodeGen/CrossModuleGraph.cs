using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>Cross-module type references resolved in the scope of each occurrence.</summary>
internal static class CrossModuleGraph
{
    /// <summary>One edge in the reference graph: a symbol (defined in one
    /// module) plus the sorted, distinct list of other modules that
    /// reference it.</summary>
    internal sealed record ReferenceEdge(
        string Module,
        string Name,
        IReadOnlyList<string> ReferencedBy);

    /// <summary>
    /// Build the reference edges for the given modules. Each edge describes
    /// a cross-module type reference: the symbol's defining module and
    /// name, plus the modules that reference it. Edges are sorted by
    /// <c>(module, name)</c> so the emitted JSON is byte-stable between
    /// runs, which matters for the committed <c>docs/generated</c> and the
    /// committed goldens.
    /// </summary>
    /// <remarks>
    /// Declaration positions use each module's semantic owner. Expression uses
    /// reuse its bound identities; the first module's symbol table cannot
    /// describe the whole system.
    /// </remarks>
    internal static IReadOnlyList<ReferenceEdge> Build(IReadOnlyList<ModuleDecl> modules)
    {
        // A transitions block's heads and sources name a type case by its
        // type (#1241, D8), which only the union that lists it tells from a
        // variant: that union is the one the name reaches from the module, by
        // the variant-domain owner's visibility walk (#613).
        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);

        // Aggregate: (defining-module, symbol-name) -> set of referencing
        // modules. HashSet to dedupe within a module and to let us sort
        // the final list deterministically.
        var edges = new Dictionary<(string Module, string Name), SortedSet<string>>();

        // Injection facts for the variant-domain owner (#613): variant payload
        // walks below go through the effective domain, not raw declarations.
        var scope = VariantDomains.InjectionScope.Build(modules);

        var uniqueModules = new HashSet<string>(modules.GroupBy(m => m.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Key), StringComparer.Ordinal);
        foreach (var module in modules.Where(m => uniqueModules.Contains(m.Name)))
        {
            var analysis = ModuleAnalysis.Build(module, modules);
            UnionDecl? UnionNamed(string name) => TransitionOwnership.UnionNamed(module, name, moduleLookup)?.Union;
            foreach (var name in CollectReferencedTypeNames(module, scope, UnionNamed))
            {
                if (analysis.VisibleTypeIdentity(name) is not { } declared)
                    continue; // built-in type, unknown, or generic parameter
                Add(declared.ModuleName, declared.Name);
            }
            foreach (var type in analysis.Typed.ReferencedTypes) AddBound(type);

            void AddBound(BoundType type)
            {
                var identity = type.Identity switch
                {
                    BoundTypeIdentity.Declared declared => declared,
                    BoundTypeIdentity.Case narrowed => new BoundTypeIdentity.Declared(narrowed.ModuleName, narrowed.UnionName),
                    _ => null,
                };
                if (identity is not null
                    && !VariantDomains.ResolveTypeOwnership(module, identity.Name, moduleLookup).IsContested
                    && analysis.DeclarationOf(type with { Identity = identity }) is { } declaration
                    && (identity.ModuleName == module.Name || (VisibilityRules.Of(declaration.Declaration)?.IsImportable() ?? true)))
                    Add(identity.ModuleName, identity.Name);
                foreach (var argument in type.TypeArguments) AddBound(argument);
            }

            void Add(string definingModule, string name)
            {
                if (definingModule == module.Name || !uniqueModules.Contains(definingModule)) return;
                var key = (definingModule, name);
                if (!edges.TryGetValue(key, out var referrers))
                {
                    referrers = new SortedSet<string>(StringComparer.Ordinal);
                    edges[key] = referrers;
                }
                referrers.Add(module.Name);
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

    private static IEnumerable<TypeRef> CollectReferencedTypeNames(
        ModuleDecl module, VariantDomains.InjectionScope scope, Func<string, UnionDecl?> unionNamed)
    {
        foreach (var decl in module.Declarations)
        {
            // A union's type cases (#1241, D8) and its own transitions block
            // (#744) reference the types they name.
            if (decl is UnionDecl union)
            {
                foreach (var typeCase in union.TypeCases)
                    foreach (var n in FlattenTypeRef(typeCase)) yield return n;
                if (union.Transitions is { } graph)
                    foreach (var n in CollectFromTransitions(graph.Entries, graph.Handles, union, unionNamed)) yield return n;
            }
            switch (decl)
            {
                case TypeAliasDecl t:
                    foreach (var n in FlattenTypeRef(t.BaseType)) yield return n;
                    foreach (var check in t.Checks)
                        if (RejectedErrorOwner(check.RejectsExpr) is { } owner) yield return TypeRef.Simple(owner);
                    break;
                case TraitDecl tr:
                    foreach (var f in tr.Fields)
                        foreach (var n in FlattenTypeRef(f.Type)) yield return n;
                    break;
                // Union / error payload references walk the EFFECTIVE domain
                // (#613 owner); injected variants only add built-in payload
                // types, which resolution drops below.
                case UnionDecl or ErrorDecl
                    when VariantDomains.DomainOf(module.Name, decl, scope) is { } domain:
                    foreach (var v in domain.EffectiveVariants)
                        foreach (var f in v.Fields)
                            foreach (var n in FlattenTypeRef(f.Type)) yield return n;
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
                        foreach (var n in FlattenTypeRef(p.Type)) yield return n;
                    foreach (var n in FlattenTypeRef(f.ReturnType)) yield return n;
                    foreach (var channel in f.RejectsChannels)
                        foreach (var n in FlattenTypeRef(channel)) yield return n;
                    break;
            }
        }
    }

    /// <summary>Shared collector for the two nominal declaration kinds
    /// (<see cref="ShapeDecl"/> / <see cref="EntityDecl"/>) that can
    /// reference external symbols through any of: field types, a
    /// shorthand <c>implements T1, T2</c> clause (<paramref
    /// name="traitImpls"/>), or the long-form <c>implement Trait { ... }</c>
    /// block (<paramref name="implementBlocks"/>). The long-form block
    /// carries the trait name as a bare identifier already — the parser
    /// forbids qualified paths there — so it resolves through the same
    /// unqualified-name lookup used for every other reference. A
    /// <c>transitions</c> block's transitions (<paramref name="entries"/>)
    /// and <c>handles</c> groups (<paramref name="handles"/>) reference what
    /// <see cref="CollectFromTransitions"/> reads, over the union of the field
    /// the block is <c>on</c> (<paramref name="targetField"/>). Like the
    /// other inputs it takes the block's lists, not the block: this helper
    /// lowers a shape and an entity alike, and a node parameter would make it
    /// a co-lowered witness of the two (CoLoweredKindConvergenceTests).</summary>
    private static IEnumerable<TypeRef> CollectFromShapeOrEntity(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ImplementBlock> implementBlocks,
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        string? targetField,
        Func<string, UnionDecl?> unionNamed)
    {
        foreach (var f in fields)
            foreach (var n in FlattenTypeRef(f.Type)) yield return n;
        foreach (var t in traitImpls)
            foreach (var n in FlattenTypeRef(t)) yield return n;
        foreach (var b in implementBlocks)
            yield return TypeRef.Simple(b.TraitName);
        var states = fields.FirstOrDefault(f => f.Name == targetField) is { } target
            ? unionNamed(target.Type.Name)
            : null;
        foreach (var n in CollectFromTransitions(entries, handles, states, unionNamed))
            yield return n;
    }

    /// <summary>
    /// What a transitions block writes (#744 with #1241, D8 and D16): each
    /// transition's parameter types; each fact group's union, which names the
    /// events a read model folds (the reference a retired <c>projection</c>
    /// carried), and its error union; a type case a fact's head names, of the
    /// group's union; and a type case an arrow's source names, of the block's
    /// state union (<paramref name="states"/>), with its type arguments. A
    /// decorating block's transitions and arrows taken from its union
    /// (<see cref="TransitionEntry.LentFrom"/>,
    /// <see cref="TransitionArrow.Inherited"/>) are the union's module's
    /// references, not the block's.
    /// </summary>
    private static IEnumerable<TypeRef> CollectFromTransitions(
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        UnionDecl? states,
        Func<string, UnionDecl?> unionNamed)
    {
        foreach (var entry in entries.Where(e => e.LentFrom is null))
        {
            foreach (var p in entry.Params)
                foreach (var n in FlattenTypeRef(p.Type)) yield return n;
            foreach (var n in SourceTypeCases(entry.Arrows, states)) yield return n;
        }
        foreach (var group in handles)
        {
            foreach (var n in FlattenTypeRef(group.Union)) yield return n;
            if (group.Rejects is { } rejects)
                foreach (var n in FlattenTypeRef(rejects)) yield return n;
            var events = unionNamed(group.Union.Name);
            foreach (var fact in group.Facts)
            {
                if (TypeCaseNamed(events, fact.Name) is { } typeCase)
                    foreach (var n in FlattenTypeRef(typeCase)) yield return n;
                foreach (var n in SourceTypeCases(fact.Arrows, states)) yield return n;
            }
        }
    }

    /// <summary>The type cases of <paramref name="states"/> the sources of
    /// <paramref name="arrows"/> name, the block's own arrows only.</summary>
    private static IEnumerable<TypeRef> SourceTypeCases(IReadOnlyList<TransitionArrow> arrows, UnionDecl? states) =>
        arrows.Where(arrow => !arrow.Inherited)
            .SelectMany(arrow => arrow.SourceVariants)
            .Select(name => TypeCaseNamed(states, name))
            .OfType<TypeRef>()
            .SelectMany(FlattenTypeRef);

    /// <summary>The type case of <paramref name="union"/> a head or a source
    /// names by its type (<see cref="UnionCases.NameOf"/>), or null.</summary>
    private static TypeRef? TypeCaseNamed(UnionDecl? union, string name) =>
        union?.TypeCases.FirstOrDefault(t => string.Equals(UnionCases.NameOf(t), name, StringComparison.Ordinal));

    /// <summary>The error a check rejects with when it names a declared
    /// member (<c>MathError.Negative</c>, also with a payload); null for an
    /// inline name, which the alias itself declares.</summary>
    private static string? RejectedErrorOwner(AstNode rejects) => rejects switch
    {
        CallExpr call => RejectedErrorOwner(call.Target),
        ConstructExpr ctor => RejectedErrorOwner(new QualifiedIdentifierExpr(ctor.Type.Name.Split('.'), ctor.Location)),
        QualifiedIdentifierExpr { Parts.Count: >= 2 } path => path.Parts[^2],
        _ => null,
    };

    private static IEnumerable<TypeRef> FlattenTypeRef(TypeRef type)
    {
        yield return type;
        foreach (var arg in type.TypeArgs)
            foreach (var n in FlattenTypeRef(arg))
                yield return n;
    }
}
