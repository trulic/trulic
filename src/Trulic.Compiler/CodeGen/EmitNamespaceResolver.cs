using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

public static class EmitNamespaceResolver
{
    public static string Resolve(ModuleDecl module, TrulicProjectConfig? config)
    {
        var prefix = module.IsExtern ? null : config?.NamespacePrefix;
        return string.IsNullOrEmpty(prefix)
            ? module.Name
            : prefix + "." + module.Name;
    }
}
