using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates <c>verify … forall</c> bindings (#200): every
/// quantified name must either match a parameter of the enclosing function
/// (its type is then inferred from the parameter), carry an explicit
/// <c>:&lt;Type&gt;</c> annotation, or be typed by its uses in the rows
/// (#1241, D12). Anything else produces
/// <see cref="DiagnosticCodes.ForallBindingUnresolved"/>.
///
/// <para>This analyzer is the lightweight static gate ahead of the
/// discharge engine in <c>Trulic.Verification</c>. The engine performs the
/// same resolution at run time but produces a more nuanced outcome
/// (<c>refused</c> / <c>unverified</c>); the compile-time diagnostic exists
/// so authors learn about a typo or missing annotation immediately at the
/// editor, not only when <c>trulic compile</c> runs.</para>
/// </summary>
public static class PropertyVerificationAnalyzer
{
    /// <param name="typedByItsUses">Whether the typing pass typed a binding
    /// by its uses, or refused it for two of them (#1241, D12): such a
    /// binding is not this rule's.</param>
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module, Func<ForallBinding, bool>? typedByItsUses = null)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var paramNames = new HashSet<string>(fn.Params.Select(p => p.Name), System.StringComparer.Ordinal);
            foreach (var block in fn.ForallBlocks)
            {
                foreach (var binding in block.Bindings)
                {
                    // A binding its uses type has a type (#1241, D12); one its
                    // uses give two types is the typing pass's error.
                    if (binding.Type is null && !paramNames.Contains(binding.Name)
                        && typedByItsUses?.Invoke(binding) != true)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ForallBindingUnresolved,
                            $"Binding '{binding.Name}' in forall claim '{block.Name}' does not name a parameter of '{fn.Name}', "
                            + $"has no type annotation, and nothing in its rows pins its type. Write `{binding.Name}: …` in the `forall` list",
                            DiagnosticSeverity.Error,
                            binding.Location));
                    }
                }
            }
        }
        return diagnostics;
    }
}
