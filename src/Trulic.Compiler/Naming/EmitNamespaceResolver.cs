using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.Naming;

public static class EmitNamespaceResolver
{
    public static string Resolve(ModuleDecl module, TrulicProjectConfig? config)
    {
        var prefix = module.IsExtern ? null
            : config?.ReferencePrefixes is { } owned && owned.TryGetValue(module.Name, out var own) ? own
            : config?.NamespacePrefix;
        return string.IsNullOrEmpty(prefix)
            ? module.Name
            : prefix + "." + module.Name;
    }
}
