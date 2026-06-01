using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Single source of truth for the C# namespace a module's generated code is
/// emitted into (#306, ADR-0006). The emit namespace is a host-binding
/// concern only: imports, <c>fulfills</c> references, doc-artifact identity,
/// and verification grouping all keep using the Trulic module name.
/// </summary>
public static class EmitNamespaceResolver
{
    /// <summary>
    /// Resolves the emit namespace for <paramref name="module"/>:
    /// <list type="number">
    /// <item>file-level <c>namespace P</c> clause → <c>P.{ModuleName}</c>
    /// (wins absolutely; never stacks on the json prefix),</item>
    /// <item>else <c>trulic.json</c> <c>namespace_prefix: P</c> →
    /// <c>P.{ModuleName}</c>,</item>
    /// <item>else the module name unchanged.</item>
    /// </list>
    /// The module name is always the immutable suffix — a prefix never
    /// replaces it.
    /// <para>
    /// Extern modules ignore the <c>trulic.json</c> prefix (rule 2): their
    /// bundled host implementation (<c>impl "…"</c>, ADR-0005) declares
    /// partial classes in a namespace fixed by the library author, and a
    /// consumer-side knob that moves the generated partials out from under
    /// that implementation can only break compilation. An extern module's
    /// own file-level <c>namespace</c> clause (rule 1) still applies — the
    /// author owns both files and keeps them in agreement.
    /// </para>
    /// </summary>
    public static string Resolve(ModuleDecl module, TrulicProjectConfig? config)
    {
        var prefix = module.NamespacePrefix
            ?? (module.IsExtern ? null : config?.NamespacePrefix);
        return string.IsNullOrEmpty(prefix)
            ? module.Name
            : prefix + "." + module.Name;
    }
}
