using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: rejection completeness (ADR-0003).
/// For each <c>pure</c> / <c>contextual</c> function whose
/// <see cref="FunctionDecl.Rejects"/> is a union of variants, emits one
/// existential VC per variant asserting an input exists that produces
/// that variant under the function's preconditions. UNSAT means a dead
/// variant (failure); SAT confirms reachability.
/// </summary>
internal static class RejectionCompletenessGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        // Implementation lands in the rejection-completeness slice.
    }
}
