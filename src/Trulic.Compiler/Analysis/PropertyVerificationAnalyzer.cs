using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Validates <c>proof</c> and <c>conjecture</c> bindings (#200): every
/// quantified name must either match a parameter of the enclosing function
/// (its type is then inferred from the parameter) or carry an explicit
/// <c>:&lt;Type&gt;</c> annotation. Anything else produces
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
    public static IEnumerable<Diagnostic> Analyze(ModuleDecl module)
    {
        var diagnostics = new List<Diagnostic>();
        foreach (var fn in module.Declarations.OfType<FunctionDecl>())
        {
            var paramNames = new HashSet<string>(fn.Params.Select(p => p.Name), System.StringComparer.Ordinal);
            foreach (var proof in fn.ProofBlocks)
            {
                foreach (var binding in proof.Bindings)
                {
                    if (binding.Type is null && !paramNames.Contains(binding.Name))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ForallBindingUnresolved,
                            $"Binding '{binding.Name}' in proof '{proof.Name}' does not name a parameter of '{fn.Name}' and has no type annotation",
                            DiagnosticSeverity.Error,
                            binding.Location));
                    }
                }
            }
            foreach (var conjecture in fn.ConjectureBlocks)
            {
                foreach (var binding in conjecture.Bindings)
                {
                    if (binding.Type is null && !paramNames.Contains(binding.Name))
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticCodes.ForallBindingUnresolved,
                            $"Binding '{binding.Name}' in conjecture '{conjecture.Name}' does not name a parameter of '{fn.Name}' and has no type annotation",
                            DiagnosticSeverity.Error,
                            binding.Location));
                    }
                }
            }
        }
        return diagnostics;
    }
}
