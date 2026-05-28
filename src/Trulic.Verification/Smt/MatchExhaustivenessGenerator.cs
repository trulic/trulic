using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Module-VC claim family: match exhaustiveness under guards (ADR-0003).
/// Fires only when the structural <c>TRULIC2030</c> check on a match
/// expression already passes — this generator covers the remaining gap
/// where every variant is named but guards leave some input uncovered.
/// One universal VC per guarded match with no wildcard.
/// </summary>
internal static class MatchExhaustivenessGenerator
{
    public static void Run(
        ModuleDecl module,
        string sourceFile,
        ModuleAnalysis analysis,
        List<VerificationResult> results,
        List<Diagnostic> diagnostics)
    {
        // Implementation lands in the match-exhaustiveness slice.
    }
}
