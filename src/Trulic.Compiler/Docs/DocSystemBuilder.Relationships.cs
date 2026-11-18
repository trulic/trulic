using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocModule> Relationships(IReadOnlyList<ModuleDecl> modules, List<DocModule> built)
    {
        var candidates = new List<DocDeclarationTarget>();
        var uniqueModules = new HashSet<string>(modules.GroupBy(m => m.Name, StringComparer.Ordinal)
            .Where(group => group.Count() == 1).Select(group => group.Key), StringComparer.Ordinal);
        foreach (var module in built)
        {
            void Add(string kind, IEnumerable<string> names)
            {
                foreach (var name in names)
                    candidates.Add(new(module.Name, kind, name, "/declarations/" + kind + "/" + Encode(name)));
            }
            Add("tag", module.Tags.Select(d => d.Name));
            Add("alias", module.Types.Select(d => d.Name));
            Add("trait", module.Traits.Select(d => d.Name));
            Add("union", module.Unions.Select(d => d.Name));
            Add("enum", module.Enums.Select(d => d.Name));
            Add("error", module.Errors.Select(d => d.Name));
            Add("shape", module.Shapes.Select(d => d.Name));
            Add("entity", module.Entities.Select(d => d.Name));
            Add("function", module.Functions.Select(d => d.Name));
        }
        var targets = candidates.GroupBy(t => (t.Module, Function: t.Kind == "function", t.Name))
            .Where(group => group.Count() == 1 && uniqueModules.Contains(group.Key.Module)).Select(group => group.Single()).Where(t => t.Kind != "tag")
            .ToDictionary(t => (t.Module, t.Kind, t.Name));
        var injections = VariantDomains.InjectionScope.Build(modules);
        var graph = CallGraph.Build(modules);
        DocDeclarationTarget? Function(string key) => graph.Modules.TryGetValue(key, out var owner)
            && graph.DisplayNames.TryGetValue(key, out var name)
            && targets.TryGetValue((owner, "function", name), out var target) ? target : null;
        var importableFunctions = new HashSet<(string Module, string Name)>(built.SelectMany(m =>
            m.Functions.Where(f => f.Visibility != DocVisibility.Private).Select(f => (m.Name, f.Name))));
        var calls = graph.BodyEdges.SelectMany(edge => edge.Value.Select(callee => (From: Function(edge.Key), To: Function(callee))))
            .Where(edge => edge.From is { } from && edge.To is { } to
                && (from.Module == to.Module || importableFunctions.Contains((to.Module, to.Name))))
            .Distinct().ToList();
        var references = CrossModuleGraph.Build(modules);
        var results = new List<DocModule>();
        for (var moduleIndex = 0; moduleIndex < built.Count; moduleIndex++)
        {
            var module = built[moduleIndex];
            var source = modules[moduleIndex];
            var analysis = ModuleAnalysis.Build(source, modules);
            var links = new List<DocDeclarationLinks>();
            foreach (var target in targets.Values.Where(t => t.Module == module.Name)
                         .OrderBy(t => t.Kind, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal))
            {
                var declaration = source.Declarations.Single(d => DeclarationName(d) == target.Name
                    && (d is FunctionDecl) == (target.Kind == "function"));
                var types = DisplayedTypes(module.Name, declaration, injections).GroupBy(t => t.Format(), StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => TypeText(g.First())).ToList();
                var users = target.Kind == "function"
                    ? calls.Where(e => e.To == target && e.From!.Module != target.Module).Select(e => e.From!.Module)
                    : references.Where(e => e.Module == target.Module && e.Name == target.Name).SelectMany(e => e.ReferencedBy);
                links.Add(new(target, users.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                    Ordered(calls.Where(e => e.From == target).Select(e => e.To!)),
                    Ordered(calls.Where(e => e.To == target).Select(e => e.From!)), types));
            }
            results.Add(module with
            {
                UsedBy = built.Where(m => m.Imports.Any(i => i.Module == module.Name)).Select(m => m.Name)
                    .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                DeclarationLinks = links,
            });

            DocTypeText TypeText(TypeRef type)
            {
                var parts = new List<DocTypePart>();
                void Write(TypeRef current)
                {
                    DocDeclarationTarget? destination = null;
                    if (analysis.VisibleTypeIdentity(current) is { } identity)
                        destination = targets.Values.SingleOrDefault(t => t.Module == identity.ModuleName
                            && t.Name == identity.Name && t.Kind != "function");
                    parts.Add(new(current.Name, destination));
                    if (current.TypeArgs.Count == 0) return;
                    parts.Add(new("<", null));
                    for (var index = 0; index < current.TypeArgs.Count; index++)
                    {
                        if (index > 0) parts.Add(new(", ", null));
                        Write(current.TypeArgs[index]);
                    }
                    parts.Add(new(">", null));
                }
                Write(type);
                return new(type.Format(), parts);
            }
        }
        return results;
    }

    private static List<DocDeclarationTarget> Ordered(IEnumerable<DocDeclarationTarget> targets) => targets.Distinct()
        .OrderBy(t => t.Module, StringComparer.Ordinal).ThenBy(t => t.Kind, StringComparer.Ordinal)
        .ThenBy(t => t.Name, StringComparer.Ordinal).ToList();

    private static string Encode(string name) => string.Concat(System.Text.Encoding.UTF8.GetBytes(name)
        .Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

    private static string? DeclarationName(AstNode node) => node switch
    {
        TypeAliasDecl d => d.Name, TraitDecl d => d.Name, UnionDecl d => d.Name, EnumDecl d => d.Name,
        ErrorDecl d => d.Name, ShapeDecl d => d.Name, EntityDecl d => d.Name, FunctionDecl d => d.Name,
        _ => null,
    };

    private static IEnumerable<TypeRef> DisplayedTypes(string module, AstNode declaration, VariantDomains.InjectionScope injections) => declaration switch
    {
        TypeAliasDecl d => [d.BaseType],
        TraitDecl d => d.Fields.Select(f => f.Type),
        UnionDecl d => d.TypeCases.Concat(VariantDomains.DomainOf(module, d, injections)!.EffectiveVariants.SelectMany(v => v.Fields.Select(f => f.Type))),
        ErrorDecl d => VariantDomains.DomainOf(module, d, injections)!.EffectiveVariants.SelectMany(v => v.Fields.Select(f => f.Type)),
        ShapeDecl d => d.Fields.Select(f => f.Type).Concat(d.TraitImpls),
        EntityDecl d => d.Fields.Select(f => f.Type).Concat(d.TraitImpls),
        FunctionDecl d => d.Params.Select(p => p.Type).Concat([d.ReturnType]).Concat(
            d.Kind == FunctionKind.Extern && ExternContracts.GetEffectiveRejects(d) is { } effective ? [effective] : d.RejectsChannels),
        _ => [],
    };
}
