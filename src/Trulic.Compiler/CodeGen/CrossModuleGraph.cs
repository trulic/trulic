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
    internal static IReadOnlyList<ReferenceEdge> Build(IReadOnlyList<ModuleDecl> modules)
    {
        // Each name is resolved in the module that writes it, as its imports
        // bring names in: two modules may each declare a type of one name.
        // A transitions block's heads and sources name a type case by its
        // type (#1241, D8), which only the union that lists it tells from a
        // variant: that union is the one the name reaches from the module, by
        // the variant-domain owner's visibility walk (#613).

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
            // A record check's owner, read as the record's construction reads it.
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

    /// <summary>A type name a module's declarations reference, with the
    /// module it is written in: null for the referring module itself, or the
    /// module that declares a union whose type case the referrer names.</summary>
    private readonly record struct Written(TypeRef Type, ModuleDecl? In);

    /// <summary>Enumerate every type-name token referenced by a module's
    /// declarations, a function's rejection channels apart, which
    /// <see cref="Build"/> reads through their owner. Generic arguments are
    /// flattened (<c>List&lt;Order&gt;</c> yields both <c>List</c> and
    /// <c>Order</c>), so downstream resolution can drop built-ins and generic
    /// containers without extra logic here.</summary>
    private static IEnumerable<Written> CollectReferencedTypeNames(
        ModuleDecl module, VariantDomains.InjectionScope scope, Func<TypeRef, (ModuleDecl Module, UnionDecl Union)?> unionNamed)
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
                    foreach (var n in FlattenTypeRef(t.BaseType)) yield return new Written(n, null);
                    foreach (var check in t.Checks)
                        if (RejectedErrorOwner(check.RejectsExpr) is { } owner) yield return new Written(TypeRef.Simple(owner), null);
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

    private static IEnumerable<TypeRef> FlattenTypeRef(TypeRef type)
    {
        yield return type;
        foreach (var arg in type.TypeArgs)
            foreach (var n in FlattenTypeRef(arg))
                yield return n;
    }
}
