using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Analyzes transition graphs for unreachable states, dead ends, and forbidden paths.
/// v0.4: graph proving, forbidden transition enforcement.
/// </summary>
public static class TransitionGraphAnalyzer
{
    /// <summary>
    /// Analyze the transition graph of a shape for structural issues.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ShapeDecl shape, SymbolTable symbols)
    {
        // TODO: Phase 1-2 implementation
        return [];
    }
}
