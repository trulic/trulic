using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Tracks tag propagation through function calls and enforces blocking rules.
/// v0.4: taint analysis, tag flow, declassification, blocking.
/// </summary>
public static class TaintAnalyzer
{
    /// <summary>
    /// Analyze tag propagation for all functions in the module.
    /// Returns diagnostics for propagation violations and blocking errors.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols)
    {
        // TODO: Phase 3 implementation
        return [];
    }
}
