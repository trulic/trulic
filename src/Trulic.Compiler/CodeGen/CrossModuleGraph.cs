using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Builds a repo-wide cross-module type reference graph for inclusion in the
/// documentation JSON artifact. The graph answers "which modules reference
/// symbol X?" without requiring a renderer to re-parse source or re-run
/// semantic analysis. Scope: cross-module type references only — function
/// calls would require full name resolution to distinguish a module prefix
/// from a union-variant accessor (e.g. <c>OrderStatus.Draft</c>), so that
/// slice of the graph is deliberately deferred.
/// </summary>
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
    /// The graph is derived directly from the module ASTs rather than the
    /// analyzer's <c>SymbolTable</c>. <c>SemanticAnalyzer.Analyze</c>
    /// returns only the first module's symbol table (with its imports
    /// merged in), which would make the reference index silently drop
    /// edges whose defining module is not transitively imported by the
    /// first module — i.e. the output would depend on module input
    /// order. Walking the modules directly is the only way to get a
    /// truly repo-wide view.
    /// </remarks>
    /// <param name="modules">Every module of the system.</param>
    /// <param name="factErrorOf">The name of the error a group of facts
    /// rejects into, read in the module that declares the group, as analysis
    /// answers it (<see cref="TransitionRejections.FactError"/>); null names
    /// none, and a group's error is then no reference.</param>
    internal static IReadOnlyList<ReferenceEdge> Build(
        IReadOnlyList<ModuleDecl> modules, Func<string, HandlesGroup, string?>? factErrorOf = null)
    {
        // Repo-wide index: every declared referenceable type (aliases,
        // traits, unions, errors, shapes, entities) mapped back to the
        // module that declares it. Built by walking the ASTs directly so
        // this is independent of the analyzer's per-module symbol
        // tables. Name collisions across modules would have been flagged
        // as diagnostics earlier in the pipeline; last-writer-wins is a
        // tolerant fallback that still produces a valid-shaped artifact.
        var symbolToModule = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var name in CollectDeclaredTypeNames(module))
                symbolToModule[name] = module.Name;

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

        foreach (var module in modules)
        {
            UnionDecl? UnionNamed(string name) => TransitionOwnership.UnionNamed(module, name, moduleLookup)?.Union;
            string? FactError(HandlesGroup group) => factErrorOf?.Invoke(module.Name, group);
            foreach (var name in CollectReferencedTypeNames(module, scope, UnionNamed, FactError).Distinct(StringComparer.Ordinal))
            {
                if (!symbolToModule.TryGetValue(name, out var definingModule))
                    continue; // built-in type, unknown, or generic parameter
                if (string.Equals(definingModule, module.Name, StringComparison.Ordinal))
                    continue; // intra-module reference — not cross-module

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

    /// <summary>Enumerate every type-name *defined* (not referenced) by
    /// a module. Covers every kind that another module can reference
    /// through a <see cref="TypeRef"/> or an implement-block trait name.
    /// <see cref="FunctionDecl"/> is omitted for
    /// the same reason the reference side is: function-call references
    /// need name resolution we don't do here.</summary>
    private static IEnumerable<string> CollectDeclaredTypeNames(ModuleDecl module)
    {
        foreach (var decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeAliasDecl t: yield return t.Name; break;
                case TraitDecl tr: yield return tr.Name; break;
                case UnionDecl u: yield return u.Name; break;
                case EnumDecl en: yield return en.Name; break;
                case ErrorDecl e: yield return e.Name; break;
                case ShapeDecl s: yield return s.Name; break;
                case EntityDecl en: yield return en.Name; break;
            }
        }
    }

    /// <summary>Enumerate every type-name token referenced by a module's
    /// declarations. Generic arguments are flattened
    /// (<c>List&lt;Order&gt;</c> yields both <c>List</c> and <c>Order</c>),
    /// so downstream resolution can drop built-ins and generic containers
    /// without extra logic here.</summary>
    private static IEnumerable<string> CollectReferencedTypeNames(
        ModuleDecl module, VariantDomains.InjectionScope scope, Func<string, UnionDecl?> unionNamed,
        Func<HandlesGroup, string?> factError)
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
                    foreach (var n in CollectFromTransitions(graph.Entries, graph.Handles, union, unionNamed, factError)) yield return n;
            }
            switch (decl)
            {
                case TypeAliasDecl t:
                    foreach (var n in FlattenTypeRef(t.BaseType)) yield return n;
                    foreach (var check in t.Checks)
                        if (RejectedErrorOwner(check.RejectsExpr) is { } owner) yield return owner;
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
                                 s.Transitions?.Entries ?? [], s.Transitions?.Handles ?? [], s.Transitions?.TargetField, unionNamed, factError))
                        yield return n;
                    break;
                case EntityDecl en:
                    foreach (var n in CollectFromShapeOrEntity(en.Fields, en.TraitImpls, en.ImplementBlocks,
                                 en.Transitions?.Entries ?? [], en.Transitions?.Handles ?? [], en.Transitions?.TargetField, unionNamed, factError))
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
    private static IEnumerable<string> CollectFromShapeOrEntity(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ImplementBlock> implementBlocks,
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        string? targetField,
        Func<string, UnionDecl?> unionNamed,
        Func<HandlesGroup, string?> factError)
    {
        foreach (var f in fields)
            foreach (var n in FlattenTypeRef(f.Type)) yield return n;
        foreach (var t in traitImpls)
            foreach (var n in FlattenTypeRef(t)) yield return n;
        foreach (var b in implementBlocks)
            yield return b.TraitName;
        var states = fields.FirstOrDefault(f => f.Name == targetField) is { } target
            ? unionNamed(target.Type.Name)
            : null;
        foreach (var n in CollectFromTransitions(entries, handles, states, unionNamed, factError))
            yield return n;
    }

    /// <summary>
    /// What a transitions block writes (#744 with #1241, D8 and D16): each
    /// transition's parameter types; each fact group's union, which names the
    /// events a read model folds (the reference a retired <c>projection</c>
    /// carried), and the error it rejects into; a type case a fact's head names, of the
    /// group's union; and a type case an arrow's source names, of the block's
    /// state union (<paramref name="states"/>), with its type arguments. A
    /// decorating block's transitions and arrows taken from its union
    /// (<see cref="TransitionEntry.LentFrom"/>,
    /// <see cref="TransitionArrow.Inherited"/>) are the union's module's
    /// references, not the block's.
    /// </summary>
    private static IEnumerable<string> CollectFromTransitions(
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        UnionDecl? states,
        Func<string, UnionDecl?> unionNamed,
        Func<HandlesGroup, string?> factError)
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
            if (factError(group) is { } error)
                yield return error;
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
    private static IEnumerable<string> SourceTypeCases(IReadOnlyList<TransitionArrow> arrows, UnionDecl? states) =>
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

    private static IEnumerable<string> FlattenTypeRef(TypeRef type)
    {
        yield return type.Name;
        foreach (var arg in type.TypeArgs)
            foreach (var n in FlattenTypeRef(arg))
                yield return n;
    }
}
