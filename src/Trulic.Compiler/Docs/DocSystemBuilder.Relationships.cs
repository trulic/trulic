using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Docs;

public static partial class DocSystemBuilder
{
    private static List<DocModule> Relationships(Context context, List<DocModule> built, ISet<string>? documented)
    {
        var modules = context.Hir;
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
            Add("const", module.Constants.Select(d => d.Name));
        }
        // Constants share the function namespace (TRULIC2003 refuses a clash), and types have their own, so a type
        // and a constant of one name are two targets; two declarations in one namespace link to neither.
        var targets = candidates.GroupBy(t => (t.Module, Value: t.Kind is "function" or "const", t.Name))
            .Where(group => group.Count() == 1 && uniqueModules.Contains(group.Key.Module)).Select(group => group.Single()).Where(t => t.Kind != "tag")
            .ToDictionary(t => (t.Module, t.Kind, t.Name));
        var targetsOf = targets.Values.ToLookup(t => t.Module, StringComparer.Ordinal);
        var typeTargets = targets.Values.Where(t => t.Kind is not ("function" or "const")).ToDictionary(t => (t.Module, t.Name));
        // The call graph still reads the written modules (#1651).
        var graph = CallGraph.Build(modules.Select(module => module.Syntax).ToList());
        DocDeclarationTarget? Function(string key) => graph.Modules.TryGetValue(key, out var owner)
            && graph.DisplayNames.TryGetValue(key, out var name)
            && targets.TryGetValue((owner, "function", name), out var target) ? target : null;
        var importableFunctions = new HashSet<(string Module, string Name)>(built.SelectMany(m =>
            m.Functions.Where(f => f.Visibility != DocVisibility.Private).Select(f => (m.Name, f.Name))));
        var calls = graph.BodyEdges.SelectMany(edge => edge.Value.Select(callee => (From: Function(edge.Key), To: Function(callee))))
            .Where(edge => edge.From is { } from && edge.To is { } to
                && (from.Module == to.Module || importableFunctions.Contains((to.Module, to.Name))))
            .Distinct().ToList();
        var callsFrom = calls.ToLookup(edge => edge.From!, edge => edge.To!);
        var callsTo = calls.ToLookup(edge => edge.To!, edge => edge.From!);
        var references = CrossModuleGraph.Build(modules, context.HirOfDeclaring).ToDictionary(e => (e.Module, e.Name), e => e.ReferencedBy);
        var importers = built.SelectMany(m => m.Imports.Select(i => (Imported: i.Module, Importer: m.Name)))
            .ToLookup(use => use.Imported, use => use.Importer, StringComparer.Ordinal);
        var constantReaders = modules
            .SelectMany(module => module.Declarations.SelectMany(HirWalk.DescendantsAndSelf).OfType<BoundConstReference>()
                .Select(read => (Constant: read.Symbol as BoundDeclarationSymbol, Reader: module.Name)))
            .Where(read => read.Constant is not null && read.Constant.Module != read.Reader)
            .ToLookup(read => (read.Constant!.Module, read.Constant.Name), read => read.Reader);
        var digests = DeclarationDigests.Of(modules, context.Redaction);
        var results = new List<DocModule>();
        for (var moduleIndex = 0; moduleIndex < built.Count; moduleIndex++)
        {
            var module = built[moduleIndex];
            var source = modules[moduleIndex];
            var analysis = source.Analysis;
            var links = new List<DocDeclarationLinks>();
            var declarations = source.Declarations.Where(d => d is not (BoundProjectionDecl or BoundUnknownDecl))
                .ToLookup(d => (Function: d is BoundFunctionDecl, Constant: d is BoundConstDecl, d.Name));
            foreach (var target in targetsOf[module.Name]
                         .OrderBy(t => t.Kind, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.Ordinal))
            {
                var declaration = declarations[(target.Kind == "function", target.Kind == "const", target.Name)].Single();
                var types = DisplayedTypes(source, declaration).GroupBy(t => t.Spelling, StringComparer.Ordinal)
                    .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => TypeText(g.First())).ToList();
                var users = target.Kind switch
                {
                    "function" => callsTo[target].Where(caller => caller.Module != target.Module).Select(caller => caller.Module),
                    "const" => constantReaders[(target.Module, target.Name)],
                    _ => references.TryGetValue((target.Module, target.Name), out var referencedBy) ? referencedBy : [],
                };
                links.Add(new(target, users.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                    Ordered(callsFrom[target]), Ordered(callsTo[target]), types)
                {
                    ListingWithheld = context.Config.Docs.Source == DocsConfig.Embedded && context.Withheld.Contains(module.Name),
                    Listing = !context.Embeds(module.Name) || documented?.Contains(module.Name) == false
                        ? null : DocListing.Of(declaration),
                    Reads = Ordered(HirWalk.DescendantsAndSelf(declaration).OfType<BoundConstReference>()
                        .Select(read => read.Symbol is BoundDeclarationSymbol constant
                            && targets.TryGetValue((constant.Module, "const", constant.Name), out var found) ? found : null)
                        .OfType<DocDeclarationTarget>()),
                    CodeDigest = digests.TryGetValue(target.Module + "." + target.Name, out var digest) ? digest : null,
                });
            }
            results.Add(module with
            {
                UsedBy = importers[module.Name].Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                DeclarationLinks = links,
            });

            DocTypeText TypeText(BoundTypeRef type)
            {
                var parts = new List<DocTypePart>();
                void Write(BoundTypeRef current)
                {
                    DocDeclarationTarget? destination = null;
                    if (analysis.VisibleTypeIdentity(current) is { } identity)
                        typeTargets.TryGetValue((identity.ModuleName, identity.Name), out destination);
                    parts.Add(new(current.Head, destination));
                    if (current.Arity == 0) return;
                    parts.Add(new("<", null));
                    var arguments = current.Arguments;
                    for (var index = 0; index < arguments.Length; index++)
                    {
                        if (index > 0) parts.Add(new(", ", null));
                        Write(arguments[index]);
                    }
                    parts.Add(new(">", null));
                }
                Write(type);
                return new(type.Spelling, parts);
            }
        }
        return results;
    }

    private static List<DocDeclarationTarget> Ordered(IEnumerable<DocDeclarationTarget> targets) => targets.Distinct()
        .OrderBy(t => t.Module, StringComparer.Ordinal).ThenBy(t => t.Kind, StringComparer.Ordinal)
        .ThenBy(t => t.Name, StringComparer.Ordinal).ToList();

    private static string Encode(string name) => string.Concat(System.Text.Encoding.UTF8.GetBytes(name)
        .Select(value => value.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

    private static IEnumerable<BoundTypeRef> DisplayedTypes(BoundModule module, BoundDecl declaration) => declaration switch
    {
        BoundTypeAliasDecl d => [d.Base],
        BoundConstDecl d => [d.Type],
        BoundTraitDecl d => d.Fields.Select(f => f.Type),
        BoundUnionDecl d => d.TypeCases.Concat(d.Variants.SelectMany(v => v.Fields.Select(f => f.Type))),
        BoundErrorDecl d => module.EffectiveVariantsOf(d).SelectMany(v => v.Fields.Select(f => f.Type)),
        BoundRecordDecl d => d.Fields.Select(f => f.Type).Concat(d.Traits),
        BoundFunctionDecl d => d.Parameters.Select(p => p.Type).Concat([d.ReturnType]).Concat(
            d.IsExtern && d.EffectiveRejectsType is { } effective ? [effective] : d.Rejects),
        _ => [],
    };
}
