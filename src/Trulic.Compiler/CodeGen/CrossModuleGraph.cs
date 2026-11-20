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
    /// <param name="factErrorOf">The error a group of facts rejects into, by
    /// its declaring module and name, read in the module that declares the
    /// group as analysis answers it (<see cref="TransitionRejections.FactError"/>);
    /// null names none, and a group's error is then no reference.</param>
    internal static IReadOnlyList<ReferenceEdge> Build(
        IReadOnlyList<ModuleDecl> modules, Func<string, HandlesGroup, (string Module, string Name)?>? factErrorOf = null)
    {
        // Each name is resolved in the module that writes it, as its imports
        // bring names in: two modules may each declare a type of one name.
        // A transitions block's heads and sources name a type case by its
        // type (#1241, D8), which only the union that lists it tells from a
        // variant: that union is the one the name reaches from the module, by
        // the variant-domain owner's visibility walk (#613).
        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);

        // Aggregate: (defining-module, symbol-name) -> set of referencing
        // modules. HashSet to dedupe within a module and to let us sort
        // the final list deterministically.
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

        // Injection facts for the variant-domain owner (#613): variant payload
        // walks below go through the effective domain, not raw declarations.
        var scope = VariantDomains.InjectionScope.Build(modules);

        foreach (var module in modules)
        {
            (ModuleDecl Module, UnionDecl Union)? UnionNamed(string name) => TransitionOwnership.UnionNamed(module, name, moduleLookup);
            foreach (var written in CollectReferencedTypeNames(module, scope, UnionNamed).Distinct())
                // A built-in type, an unknown name or a generic parameter
                // resolves to no module.
                if (VariantDomains.VisibleTypeDeclaringModule(written.In ?? module, written.Name, moduleLookup) is { } defining)
                    Add(defining.Name, written.Name, module.Name);
            // A function's channel may be written behind a module qualifier
            // (`rejects L.E`, `rejects L.E.Low`), so it is read through the
            // owner it names in this module (RejectionChannels), not by its
            // spelling: an error, or an alias's or a record's rejections. The
            // scope is built only for a module whose functions name a channel.
            var rejecting = module.Declarations.OfType<FunctionDecl>().Where(function => function.Rejects is not null).ToList();
            var domains = rejecting.Count == 0 ? null : RejectionScope.For(module, modules).Domains;
            foreach (var function in rejecting)
                foreach (var channel in RejectionChannels.Of(function, domains!).Entries)
                    if (channel.Group is { DeclaringModule: { } declaring } owner && moduleLookup.ContainsKey(declaring))
                        Add(declaring, owner.Name, module.Name);
            // A group's error is the one its first check rejects with, which
            // a check that reads a value names by no type.
            if (factErrorOf is not null)
                foreach (var group in TransitionRejections.BlocksOf(module).SelectMany(block => block.Handles))
                    if (factErrorOf(module.Name, group) is { } error)
                        Add(error.Module, error.Name, module.Name);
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

    /// <summary>A type name a module's declarations reference, with the
    /// module it is written in: null for the referring module itself, or the
    /// module that declares a union whose type case the referrer names.</summary>
    private readonly record struct Written(string Name, ModuleDecl? In);

    /// <summary>Enumerate every type-name token referenced by a module's
    /// declarations, a function's rejection channels apart, which
    /// <see cref="Build"/> reads through their owner. Generic arguments are
    /// flattened (<c>List&lt;Order&gt;</c> yields both <c>List</c> and
    /// <c>Order</c>), so downstream resolution can drop built-ins and generic
    /// containers without extra logic here.</summary>
    private static IEnumerable<Written> CollectReferencedTypeNames(
        ModuleDecl module, VariantDomains.InjectionScope scope, Func<string, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
    {
        foreach (var decl in module.Declarations)
        {
            // A union's type cases (#1241, D8) and its own transitions block
            // (#744) reference the types they name.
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
                    foreach (var n in Names(t.BaseType)) yield return n;
                    foreach (var check in t.Checks)
                        if (RejectedErrorOwner(check.RejectsExpr) is { } owner) yield return new Written(owner, null);
                    break;
                case TraitDecl tr:
                    foreach (var f in tr.Fields)
                        foreach (var n in Names(f.Type)) yield return n;
                    break;
                // Union / error payload references walk the EFFECTIVE domain
                // (#613 owner); injected variants only add built-in payload
                // types, which resolution drops below.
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
    private static IEnumerable<Written> CollectFromShapeOrEntity(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ImplementBlock> implementBlocks,
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        string? targetField,
        Func<string, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
    {
        foreach (var f in fields)
            foreach (var n in Names(f.Type)) yield return n;
        foreach (var t in traitImpls)
            foreach (var n in Names(t)) yield return n;
        foreach (var b in implementBlocks)
            yield return new Written(b.TraitName, null);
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
    /// carried); a type case a fact's head names, of the
    /// group's union; and a type case an arrow's source names, of the block's
    /// state union (<paramref name="states"/>), with its type arguments,
    /// each read in the union's module, which wrote it. A
    /// decorating block's transitions and arrows taken from its union
    /// (<see cref="TransitionEntry.LentFrom"/>,
    /// <see cref="TransitionArrow.Inherited"/>) are the union's module's
    /// references, not the block's.
    /// </summary>
    private static IEnumerable<Written> CollectFromTransitions(
        IReadOnlyList<TransitionEntry> entries,
        IReadOnlyList<HandlesGroup> handles,
        (ModuleDecl Module, UnionDecl Union)? states,
        Func<string, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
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
            var events = unionNamed(group.Union.Name);
            foreach (var fact in group.Facts)
            {
                if (TypeCaseNamed(events?.Union, fact.Name) is { } typeCase)
                    foreach (var n in Names(typeCase, events!.Value.Module)) yield return n;
                foreach (var n in SourceTypeCases(fact.Arrows, states)) yield return n;
            }
        }
    }

    /// <summary>The type cases of <paramref name="states"/> the sources of
    /// <paramref name="arrows"/> name, the block's own arrows only, each in
    /// the union's module.</summary>
    private static IEnumerable<Written> SourceTypeCases(
        IReadOnlyList<TransitionArrow> arrows, (ModuleDecl Module, UnionDecl Union)? states) =>
        arrows.Where(arrow => !arrow.Inherited)
            .SelectMany(arrow => arrow.SourceVariants)
            .Select(name => TypeCaseNamed(states?.Union, name))
            .OfType<TypeRef>()
            .SelectMany(typeCase => Names(typeCase, states!.Value.Module));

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

    /// <summary>The names <paramref name="type"/> writes, read in
    /// <paramref name="writtenIn"/>, or in the referring module when null.</summary>
    private static IEnumerable<Written> Names(TypeRef type, ModuleDecl? writtenIn = null) =>
        FlattenTypeRef(type).Select(name => new Written(name, writtenIn));

    private static IEnumerable<string> FlattenTypeRef(TypeRef type)
    {
        yield return type.Name;
        foreach (var arg in type.TypeArgs)
            foreach (var n in FlattenTypeRef(arg))
                yield return n;
    }
}
