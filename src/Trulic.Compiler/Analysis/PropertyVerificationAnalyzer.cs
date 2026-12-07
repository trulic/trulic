using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

public static class PropertyVerificationAnalyzer
{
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
