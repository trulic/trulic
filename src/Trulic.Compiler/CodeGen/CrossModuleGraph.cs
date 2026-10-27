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
    internal static IReadOnlyList<ReferenceEdge> Build(IReadOnlyList<ModuleDecl> modules)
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

        // Aggregate: (defining-module, symbol-name) -> set of referencing
        // modules. HashSet to dedupe within a module and to let us sort
        // the final list deterministically.
        var edges = new Dictionary<(string Module, string Name), SortedSet<string>>();

        // Injection facts for the variant-domain owner (#613): variant payload
        // walks below go through the effective domain, not raw declarations.
        var scope = VariantDomains.InjectionScope.Build(modules);

        foreach (var module in modules)
        {
            foreach (var name in CollectReferencedTypeNames(module, scope).Distinct(StringComparer.Ordinal))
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
    /// <see cref="ProjectionDecl"/> is omitted because a projection's
    /// name is not a referenceable type — it's a pipeline from an event
    /// union to a read model. <see cref="FunctionDecl"/> is omitted for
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
        ModuleDecl module, VariantDomains.InjectionScope scope)
    {
        foreach (var decl in module.Declarations)
        {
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
                    foreach (var n in CollectFromShapeOrEntity(s.Fields, s.TraitImpls, s.ImplementBlocks)) yield return n;
                    break;
                case EntityDecl en:
                    foreach (var n in CollectFromShapeOrEntity(en.Fields, en.TraitImpls, en.ImplementBlocks)) yield return n;
                    break;
                case FunctionDecl f:
                    foreach (var p in f.Params)
                        foreach (var n in FlattenTypeRef(p.Type)) yield return n;
                    foreach (var n in FlattenTypeRef(f.ReturnType)) yield return n;
                    foreach (var channel in f.RejectsChannels)
                        foreach (var n in FlattenTypeRef(channel)) yield return n;
                    break;
                case ProjectionDecl p:
                    // The event union the projection consumes is a
                    // TypeRef — it's the canonical cross-module reference
                    // for event-sourced projections. The projection's own
                    // state shape is declared in the same module by
                    // convention, so we don't treat the projection name
                    // itself as a reference.
                    foreach (var n in FlattenTypeRef(p.EventUnion)) yield return n;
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
    /// unqualified-name lookup used for every other reference.</summary>
    private static IEnumerable<string> CollectFromShapeOrEntity(
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<TypeRef> traitImpls,
        IReadOnlyList<ImplementBlock> implementBlocks)
    {
        foreach (var f in fields)
            foreach (var n in FlattenTypeRef(f.Type)) yield return n;
        foreach (var t in traitImpls)
            foreach (var n in FlattenTypeRef(t)) yield return n;
        foreach (var b in implementBlocks)
            yield return b.TraitName;
    }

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
