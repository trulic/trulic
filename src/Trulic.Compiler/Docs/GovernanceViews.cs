using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

internal static class GovernanceViews
{
    internal sealed record RequirementEntry(
        string Id,
        IReadOnlyList<Anchor> FulfilledBy);

    internal sealed record Anchor(
        string Module,
        string Kind,
        string Function,        // owning function for a function and a function verification; empty otherwise
        string? Verification,   // verify-block name when Kind == "verification"
        string? Shape,          // shape/entity name when Kind == "transition" or for a transitions-block verification
        string? Transition,     // "Source -> Target" when Kind == "transition"
        string? TypeAlias = null); // owning type alias for a type alias's verification

    internal sealed record TagEntry(
        string Name,
        IReadOnlyList<TagDeclaration> DeclaredIn,
        IReadOnlyList<TagApplicationSite> AppliedTo,
        IReadOnlyList<string> PropagatesThrough);

    internal sealed record TagDeclaration(
        string Module,
        bool Propagates,
        bool Redacts,
        string? Doc);

    internal sealed record TagApplicationSite(
        string Module,
        string Target,
        string Owner,           // shape/entity/union/error/function name the target belongs to
        string? Field);         // field name for field, Variant.Field for variantField, param name for param, verify-block name for assertion; null for shape/entity/return

    internal static List<string> RequirementsOf(BoundFunctionDecl function) =>
        function.Fulfills
            .Concat(function.Verify.SelectMany(v => v.Fulfills))
            .Concat(function.Forall.SelectMany(p => p.Fulfills))
            .Distinct()
            .ToList();

    internal static IReadOnlyList<RequirementEntry> BuildRequirements(
        IReadOnlyList<BoundModule> modules, DocRedaction redaction)
    {
        var byId = new Dictionary<string, List<Anchor>>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var func in module.DeclarationsOf<BoundFunctionDecl>())
            {
                var protect = redaction.Implementations.Contains(module.Name + "." + func.Name);
                IEnumerable<string> requirements = protect ? RequirementsOf(func) : func.Fulfills;
                foreach (var req in requirements)
                    Add(byId, req, new Anchor(module.Name, "function", func.Name, null, null, null));

                if (protect) continue;
                foreach (var vb in func.Verify)
                    foreach (var req in vb.Fulfills)
                        Add(byId, req, new Anchor(module.Name, "verification", func.Name, vb.Name, null, null));

                foreach (var fb in func.Forall)
                    foreach (var req in fb.Fulfills)
                        Add(byId, req, new Anchor(module.Name, "verification", func.Name, fb.Name, null, null));
            }

            foreach (var alias in module.DeclarationsOf<BoundTypeAliasDecl>())
                foreach (var vb in alias.Verify)
                    foreach (var req in vb.Fulfills)
                        Add(byId, req, new Anchor(module.Name, "verification", string.Empty, vb.Name, null, null, alias.Name));

            string Disclose(BoundExpr value) => redaction.Disclose(module, value);
            var entered = TransitionTargets.EnteredCasesOf(module.Analysis);
            foreach (var shape in module.DeclarationsOf<BoundShapeDecl>())
                CollectTransitionFulfils(byId, module.Name, shape.Name, shape.Transitions, entered, Disclose);

            foreach (var entity in module.DeclarationsOf<BoundEntityDecl>())
                CollectTransitionFulfils(byId, module.Name, entity.Name, entity.Transitions, entered, Disclose);

            foreach (var union in module.DeclarationsOf<BoundUnionDecl>())
                CollectTransitionFulfils(byId, module.Name, union.Name, union.Transitions, entered, Disclose);
        }

        return byId
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new RequirementEntry(kv.Key, SortAnchors(kv.Value)))
            .ToList();
    }

    /// <param name="declaring">The modules whose tag declarations decide which tags propagate, such as the modules
    /// of referenced projects too; null for <paramref name="modules"/>.</param>
    internal static IReadOnlyList<TagEntry> BuildTagGovernance(
        IReadOnlyList<BoundModule> modules, IReadOnlyList<BoundModule>? declaring = null)
    {
        var propagates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in declaring ?? modules)
            foreach (var tag in module.DeclarationsOf<BoundTagDecl>())
                if (tag.Propagates)
                    propagates.Add(tag.Name);

        var declarations = new Dictionary<string, List<TagDeclaration>>(StringComparer.Ordinal);
        var applications = new Dictionary<string, List<TagApplicationSite>>(StringComparer.Ordinal);
        var propagatesThrough = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var tag in module.DeclarationsOf<BoundTagDecl>())
                declarations.GetOrAdd(tag.Name).Add(
                    new TagDeclaration(module.Name, tag.Propagates, tag.Redacts, tag.Doc));

            foreach (var shape in module.DeclarationsOf<BoundShapeDecl>())
                CollectShapeOrEntityTagApplications(applications, module.Name, shape.Name, "shape", shape.Tags, shape.Fields);

            foreach (var entity in module.DeclarationsOf<BoundEntityDecl>())
                CollectShapeOrEntityTagApplications(applications, module.Name, entity.Name, "entity", entity.Tags, entity.Fields);

            foreach (var union in module.DeclarationsOf<BoundUnionDecl>())
                CollectVariantTagApplications(applications, module.Name, union.Name, union.Variants);
            foreach (var error in module.DeclarationsOf<BoundErrorDecl>())
                CollectVariantTagApplications(applications, module.Name, error.Name, error.Variants);

            foreach (var func in module.DeclarationsOf<BoundFunctionDecl>())
            {
                var qualifiedName = $"{module.Name}.{func.Name}";

                foreach (var param in func.Parameters)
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

                foreach (var ta in func.Tags)
                    applications.GetOrAdd(ta.Name).Add(new TagApplicationSite(module.Name, "function", func.Name, null));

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
        BoundTransitions? transitions,
        TransitionTargets.EnteredCases entered, Func<BoundExpr, string> disclose)
    {
        if (transitions is null) return;
        foreach (var vb in transitions.Verify)
            foreach (var req in vb.Fulfills)
                Add(byId, req, new Anchor(module, "verification", string.Empty, vb.Name, owner, null));
        foreach (var fb in transitions.Forall)
            foreach (var req in fb.Fulfills)
                Add(byId, req, new Anchor(module, "verification", string.Empty, fb.Name, owner, null));

        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                if (arrow.Fulfills.Length == 0) continue;
                var label = $"{TransitionCoverage.CommandKey(transitions, entry)}: {FormatArrow(arrow, entered, disclose)}";
                foreach (var req in arrow.Fulfills)
                    Add(byId, req, new Anchor(module, "transition", string.Empty, null, owner, label));
            }
        }
    }

    internal static string FormatArrow(BoundTransitionArrow arrow, TransitionTargets.EnteredCases entered, Func<BoundExpr, string> disclose)
    {
        var sources = arrow.FromAny ? "_"
            : string.Join("|", arrow.FromInit ? arrow.Sources.Prepend("init") : arrow.Sources);
        // A value that enters a type case (#744 with #1241, D8) names the case.
        var target = arrow.TargetState is { } written ? entered.Of(arrow) ?? written
            : arrow.Updates.Length > 0
                ? "with { " + string.Join(", ", arrow.Updates.Select(update =>
                    $"{string.Join(".", update.Path)}: {disclose(update.Value)}")) + " }"
                : "unchanged";
        // A guarded arrow (#744) is told apart from its siblings by its guard.
        return arrow.Guard is { } guard
            ? $"{sources} -> {target} when {disclose(guard)}"
            : $"{sources} -> {target}";
    }

    private static void CollectShapeOrEntityTagApplications(
        Dictionary<string, List<TagApplicationSite>> applications,
        string module,
        string owner,
        string kind,
        IReadOnlyList<BoundTag> ownerTags,
        IReadOnlyList<BoundField> fields)
    {
        foreach (var ta in ownerTags)
            applications.GetOrAdd(ta.Name).Add(new TagApplicationSite(module, kind, owner, null));
        foreach (var field in fields)
            foreach (var ta in field.Tags)
                applications.GetOrAdd(ta.Name).Add(new TagApplicationSite(module, "field", owner, field.Name));
    }

    private static void CollectVariantTagApplications(
        Dictionary<string, List<TagApplicationSite>> applications,
        string module,
        string owner,
        IReadOnlyList<BoundVariant> variants)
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
