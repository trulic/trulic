using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: check satisfiability (ADR-0003).
/// For each shape / entity / refined-type alias with one or more
/// <c>check</c> clauses, emits an existential VC asserting that some
/// value of the type satisfies the conjunction of all clauses.
/// UNSAT means the type is uninhabited (a failure); SAT renders the
/// witness as a documentation example.
/// </summary>
internal static class CheckSatisfiabilityGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        // Implementation lands in the check-satisfiability slice.
        // The generator presence here lets ModuleVcGenerator wire all four
        // families uniformly from day one; family-specific encoding logic
        // arrives behind this entry point.
    }
}
