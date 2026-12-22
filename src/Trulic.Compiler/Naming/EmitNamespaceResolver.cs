using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Naming;

public static class EmitNamespaceResolver
{
    internal static IEnumerable<(ParsedModule Owner, string Namespace)> Flows(
        IReadOnlyList<ParsedModule> modules, TrulicProjectConfig? config) =>
        modules.Where(m => TransitionFacts.Participates(VariantDomains.TryModuleSyntax(m)))
            .GroupBy(m => config?.ProjectOf(m.Name))
            .Select(g => g.OrderBy(m => m.Name, StringComparer.Ordinal).First())
            .Select(owner => (owner, Resolve(owner, config) + ".__Trulic"));

    internal static (ParsedModule Owner, string Namespace) FlowOf(
        ParsedModule module, IReadOnlyList<ParsedModule> modules, TrulicProjectConfig? config) =>
        Flows(modules, config).First(f => config?.ProjectOf(f.Owner.Name) == config?.ProjectOf(module.Name));

    public static string Resolve(ParsedModule module, TrulicProjectConfig? config) =>
        Resolve(module.Name, module.SyntaxTree is { } tree && ModuleSyntax.Of(tree)?.IsExtern == true, config);

    internal static string Resolve(Hir.BoundModule module, TrulicProjectConfig? config) =>
        Resolve(module.Name, module.IsExtern, config);

    /// <summary>The C# namespace the module <paramref name="moduleName"/> emits into: an <c>extern</c> module keeps its
    /// own name, any other takes its configured prefix.</summary>
    public static string Resolve(string moduleName, bool isExtern, TrulicProjectConfig? config)
    {
        var prefix = isExtern ? null
            : config?.ReferencePrefixes is { } owned && owned.TryGetValue(moduleName, out var own) ? own
            : config?.NamespacePrefix;
        return string.IsNullOrEmpty(prefix)
            ? moduleName
            : prefix + "." + moduleName;
    }
}
