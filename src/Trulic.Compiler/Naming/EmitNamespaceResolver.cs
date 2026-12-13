using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.Naming;

public static class EmitNamespaceResolver
{
    public static string Resolve(ModuleDecl module, TrulicProjectConfig? config) =>
        Resolve(module.Name, module.IsExtern, config);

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
