using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

internal static class ComplexityCeilingAnalyzer
{
    public static IEnumerable<Diagnostic> Analyze(
        ModuleDecl module, int maximum, ModuleAnalysis? analysis = null)
    {
        foreach (var owner in DocOutcomeOwners.Of(module, analysis))
        {
            if (!ComplexityPolicy.ComplexityPolicyFunctions.Exceeds(owner.Cc, maximum)) continue;
            var kind = owner.Kind switch { "function" => "Function", "check" => "Check owner", "transition" => "Transition", _ => "Fact group" };
            yield return new Diagnostic(DiagnosticCodes.ComplexityCeilingExceeded,
                $"{kind} '{owner.Target}' has cyclomatic complexity {owner.Cc}, above the configured maximum of {maximum}.",
                DiagnosticSeverity.Warning, owner.Location);
        }
    }
}
