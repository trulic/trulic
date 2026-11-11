using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Builds repo-wide governance views from the module ASTs: a Requirements
/// Coverage index (who fulfils each referenced external identifier) and a
/// Tag Governance index (where each tag is declared and applied). Both
/// views are emitted as top-level arrays on the doc artifact so renderers
/// can surface them as dedicated pages without re-parsing source or
/// re-running semantic analysis.
/// </summary>
internal static class GovernanceViews
{
    /// <summary>One requirement (or other external identifier) and the
    /// complete list of places that claim to fulfil it.
    /// <see cref="Anchor"/> values are sorted and deduplicated so the
    /// emitted JSON is byte-stable across runs.</summary>
    internal sealed record RequirementEntry(
        string Id,
        IReadOnlyList<Anchor> FulfilledBy);

    /// <summary>A single pointer to where a <c>fulfils</c> annotation
    /// appears. <see cref="Kind"/> is one of <c>function</c>,
    /// <c>verification</c> (a verify block, with or without <c>forall</c>),
    /// or <c>transition</c>; the remaining fields disambiguate within a
    /// module. A verification names its owner in exactly one of
    /// <see cref="Function"/>, <see cref="Shape"/> or <see cref="TypeAlias"/>.</summary>
    internal sealed record Anchor(
        string Module,
        string Kind,
        string Function,        // owning function for a function and a function verification; empty otherwise
        string? Verification,   // verify-block name when Kind == "verification"
        string? Shape,          // shape/entity name when Kind == "transition" or for a transitions-block verification
        string? Transition,     // "Source -> Target" when Kind == "transition"
        string? TypeAlias = null); // owning type alias for a type alias's verification

    /// <summary>One tag and every site where it's declared, applied, or
    /// propagated. Always reflects the current module graph; nothing
    /// here is derived from semantic analysis.</summary>
    internal sealed record TagEntry(
        string Name,
        IReadOnlyList<TagDeclaration> DeclaredIn,
        IReadOnlyList<TagApplicationSite> AppliedTo,
        IReadOnlyList<string> PropagatesThrough);

    internal sealed record TagDeclaration(
        string Module,
        bool Propagates,
        IReadOnlyList<string> Blocks);

    /// <summary>A single tag application. <see cref="Target"/> is
    /// <c>field</c>, <c>variantField</c>, <c>param</c>, <c>return</c>,
    /// <c>shape</c>, <c>entity</c>, or <c>assertion</c> — matching the AST
    /// node that carried the <see cref="Ast.TagApplication"/>.</summary>
    internal sealed record TagApplicationSite(
        string Module,
        string Target,
        string Owner,           // shape/entity/union/error/function name the target belongs to
        string? Field);         // field name for field, Variant.Field for variantField, param name for param, verify-block name for assertion; null for shape/entity/return

    /// <summary>
    /// Build the requirements coverage view. Every <c>fulfills</c>
    /// annotation on a function, verify block (of a function, a type alias
    /// or a transitions block), or transition arrow
    /// becomes an <see cref="Anchor"/> under the requirement id it
    /// references. Requirement ids are sorted ordinally, anchors within
    /// a requirement are sorted by <c>(module, kind, function,
    /// verification/transition)</c>.
    /// </summary>
    internal static IReadOnlyList<RequirementEntry> BuildRequirements(
        IReadOnlyList<ModuleDecl> modules)
    {
        var byId = new Dictionary<string, List<Anchor>>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                foreach (var req in func.Fulfills)
                    Add(byId, req, new Anchor(module.Name, "function", func.Name, null, null, null));

                foreach (var vb in func.VerifyBlocks)
                    foreach (var req in vb.Fulfills)
                        Add(byId, req, new Anchor(module.Name, "verification", func.Name, vb.Name, null, null));

                foreach (var fb in func.ForallBlocks)
                    foreach (var req in fb.Fulfills)
                        Add(byId, req, new Anchor(module.Name, "verification", func.Name, fb.Name, null, null));
            }

            foreach (var alias in module.Declarations.OfType<TypeAliasDecl>())
                foreach (var vb in alias.VerifyBlocks)
                    foreach (var req in vb.Fulfills)
                        Add(byId, req, new Anchor(module.Name, "verification", string.Empty, vb.Name, null, null, alias.Name));

            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                CollectTransitionFulfils(byId, module.Name, shape.Name, shape.Transitions);

            foreach (var entity in module.Declarations.OfType<EntityDecl>())
                CollectTransitionFulfils(byId, module.Name, entity.Name, entity.Transitions);

            foreach (var union in module.Declarations.OfType<UnionDecl>())
                CollectTransitionFulfils(byId, module.Name, union.Name, union.Transitions);
        }

        return byId
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new RequirementEntry(kv.Key, SortAnchors(kv.Value)))
            .ToList();
    }

    /// <summary>
    /// Build the tag governance view. Iterates every tag declaration
    /// and every tag application in the module graph. Tags applied but
    /// never declared still appear (with an empty <see
    /// cref="TagEntry.DeclaredIn"/>) so drift is visible; tags declared
    /// but never applied also appear (with an empty <see
    /// cref="TagEntry.AppliedTo"/>).
    /// </summary>
    internal static IReadOnlyList<TagEntry> BuildTagGovernance(
        IReadOnlyList<ModuleDecl> modules)
    {
        // Pre-pass: build the set of propagating tag names. We need
        // this set complete before walking parameter tags, because a
        // tag declared in a later module can still propagate through a
        // function in an earlier module — the order of `modules` is
        // not significant. The pre-pass is cheap (one pass over
        // top-level TagDecl nodes) and lets the main pass collect
        // declarations, applications, and propagation sites in a
        // single sweep without a second walk over the module graph.
        var propagates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var tag in module.Declarations.OfType<TagDecl>())
                if (tag.Propagates)
                    propagates.Add(tag.Name);

        var declarations = new Dictionary<string, List<TagDeclaration>>(StringComparer.Ordinal);
        var applications = new Dictionary<string, List<TagApplicationSite>>(StringComparer.Ordinal);
        var propagatesThrough = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var tag in module.Declarations.OfType<TagDecl>())
                declarations.GetOrAdd(tag.Name).Add(
                    new TagDeclaration(module.Name, tag.Propagates, tag.Blocks.OrderBy(b => b, StringComparer.Ordinal).ToList()));

            foreach (var shape in module.Declarations.OfType<ShapeDecl>())
                CollectShapeOrEntityTagApplications(applications, module.Name, shape.Name, "shape", shape.Tags, shape.Fields);

            foreach (var entity in module.Declarations.OfType<EntityDecl>())
                CollectShapeOrEntityTagApplications(applications, module.Name, entity.Name, "entity", entity.Tags, entity.Fields);

            // Union/error variant fields carry tags (#117): events and errors
            // declare which fields legitimately hold tagged data.
            foreach (var union in module.Declarations.OfType<UnionDecl>())
                CollectVariantTagApplications(applications, module.Name, union.Name, union.Variants);
            foreach (var error in module.Declarations.OfType<ErrorDecl>())
                CollectVariantTagApplications(applications, module.Name, error.Name, error.Variants);

            foreach (var func in module.Declarations.OfType<FunctionDecl>())
            {
                // `Module.Function` is loop-invariant w.r.t. the
                // param/tag loops below, so build it once per function
                // rather than once per (param, tag) pair.
                var qualifiedName = $"{module.Name}.{func.Name}";

                foreach (var param in func.Params)
                {
                    foreach (var ta in param.Tags)
                    {
                        applications.GetOrAdd(ta.Name).Add(
                            new TagApplicationSite(module.Name, "param", func.Name, param.Name));
                        if (propagates.Contains(ta.Name))
                        {
                            if (!propagatesThrough.TryGetValue(ta.Name, out var set))
                            {
                                set = new SortedSet<string>(StringComparer.Ordinal);
                                propagatesThrough[ta.Name] = set;
                            }
                            set.Add(qualifiedName);
                        }
                    }
                }

                // Return-type tag annotations (#117): the function's declared
                // output contract is an application site of its own kind.
                foreach (var ta in func.ReturnTags)
                {
                    applications.GetOrAdd(ta.Name).Add(
                        new TagApplicationSite(module.Name, "return", func.Name, null));
                    if (propagates.Contains(ta.Name))
                    {
                        if (!propagatesThrough.TryGetValue(ta.Name, out var set))
                        {
                            set = new SortedSet<string>(StringComparer.Ordinal);
                            propagatesThrough[ta.Name] = set;
                        }
                        set.Add(qualifiedName);
                    }
                }

                foreach (var vb in func.VerifyBlocks)
                    foreach (var a in vb.Assertions)
                        if (a.Expected.TaggedWith is { } taggedWith)
                            foreach (var ta in taggedWith)
                                applications.GetOrAdd(ta.Name).Add(
                                    new TagApplicationSite(module.Name, "assertion", func.Name, vb.Name));
            }
        }

        var allNames = declarations.Keys
            .Concat(applications.Keys)
            .Concat(propagatesThrough.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal);

        return allNames
            .Select(name => new TagEntry(
                name,
                declarations.TryGetValue(name, out var d)
                    ? (IReadOnlyList<TagDeclaration>)d.OrderBy(x => x.Module, StringComparer.Ordinal).ToList()
                    : Array.Empty<TagDeclaration>(),
                applications.TryGetValue(name, out var a)
                    ? SortSites(a)
                    : Array.Empty<TagApplicationSite>(),
                propagatesThrough.TryGetValue(name, out var p)
                    ? (IReadOnlyList<string>)p.ToList()
                    : Array.Empty<string>()))
            .ToList();
    }

    private static void CollectTransitionFulfils(
        Dictionary<string, List<Anchor>> byId,
        string module,
        string owner,
        TransitionsBlock? transitions)
    {
        if (transitions is null) return;
        foreach (var vb in transitions.VerifyBlocks)
            foreach (var req in vb.Fulfills)
                Add(byId, req, new Anchor(module, "verification", string.Empty, vb.Name, owner, null));
        foreach (var fb in transitions.ForallBlocks)
            foreach (var req in fb.Fulfills)
                Add(byId, req, new Anchor(module, "verification", string.Empty, fb.Name, owner, null));

        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                if (arrow.Fulfills.Count == 0) continue;
                var label = $"{entry.Name}: {FormatArrow(arrow)}";
                foreach (var req in arrow.Fulfills)
                    Add(byId, req, new Anchor(module, "transition", string.Empty, null, owner, label));
            }
        }
    }

    internal static string FormatArrow(TransitionArrow arrow)
    {
        // A whole record's arrow (#744) starts from `_` and enters no state;
        // an arrow that names no state keeps its own.
        var sources = arrow.FromAny ? "_"
            : string.Join("|", arrow.FromInit ? arrow.SourceVariants.Prepend("init") : arrow.SourceVariants);
        // A value that enters a type case (#744 with #1241, D8) names the case.
        var target = arrow.TargetVariant is { } written ? arrow.EnteredCase ?? CommonEmitter.ResolveVariantName(written)
            : arrow.WithUpdates.Count > 0
                ? "with { " + string.Join(", ", arrow.WithUpdates.Select(update =>
                    $"{string.Join(".", update.Path)}: {TrulicExpressionFormatter.Format(update.Value)}")) + " }"
                : "unchanged";
        // A guarded arrow (#744) is told apart from its siblings by its guard.
        return arrow.Guard is { } guard
            ? $"{sources} -> {target} when {TrulicExpressionFormatter.Format(guard)}"
            : $"{sources} -> {target}";
    }

    private static void CollectShapeOrEntityTagApplications(
        Dictionary<string, List<TagApplicationSite>> applications,
        string module,
        string owner,
        string kind,
        IReadOnlyList<TagApplication> ownerTags,
        IReadOnlyList<FieldDecl> fields)
    {
        foreach (var ta in ownerTags)
            applications.GetOrAdd(ta.Name).Add(new TagApplicationSite(module, kind, owner, null));
        foreach (var field in fields)
            foreach (var ta in field.Tags)
                applications.GetOrAdd(ta.Name).Add(new TagApplicationSite(module, "field", owner, field.Name));
    }

    /// <summary>
    /// Collects tag applications on union/error variant fields (#117). The
    /// owner is the union/error name; the field entry is <c>Variant.Field</c>
    /// so a reader can locate the exact variant.
    /// </summary>
    private static void CollectVariantTagApplications(
        Dictionary<string, List<TagApplicationSite>> applications,
        string module,
        string owner,
        IReadOnlyList<UnionVariant> variants)
    {
        foreach (var variant in variants)
            foreach (var field in variant.Fields)
                foreach (var ta in field.Tags)
                    applications.GetOrAdd(ta.Name).Add(
                        new TagApplicationSite(module, "variantField", owner, $"{variant.Name}.{field.Name}"));
    }

    private static void Add(Dictionary<string, List<Anchor>> byId, string req, Anchor anchor)
    {
        if (!byId.TryGetValue(req, out var list))
        {
            list = new List<Anchor>();
            byId[req] = list;
        }
        list.Add(anchor);
    }

    private static List<Anchor> SortAnchors(IEnumerable<Anchor> anchors) =>
        anchors
            .Distinct()
            .OrderBy(a => a.Module, StringComparer.Ordinal)
            .ThenBy(a => a.Kind, StringComparer.Ordinal)
            .ThenBy(a => a.Function, StringComparer.Ordinal)
            .ThenBy(a => a.Verification ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(a => a.Shape ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(a => a.TypeAlias ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(a => a.Transition ?? string.Empty, StringComparer.Ordinal)
            .ToList();

    private static List<TagApplicationSite> SortSites(IEnumerable<TagApplicationSite> sites) =>
        sites
            .Distinct()
            .OrderBy(s => s.Module, StringComparer.Ordinal)
            .ThenBy(s => s.Target, StringComparer.Ordinal)
            .ThenBy(s => s.Owner, StringComparer.Ordinal)
            .ThenBy(s => s.Field ?? string.Empty, StringComparer.Ordinal)
            .ToList();
}

internal static class DictionaryListExtensions
{
    internal static List<TValue> GetOrAdd<TKey, TValue>(
        this Dictionary<TKey, List<TValue>> dict, TKey key) where TKey : notnull
    {
        if (!dict.TryGetValue(key, out var list))
        {
            list = new List<TValue>();
            dict[key] = list;
        }
        return list;
    }
}
