using System.Collections.Generic;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>#597 — stub: the check is not implemented yet.</summary>
public static class ForeignVariantPatternAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(ModuleDecl module, SymbolTable symbols) =>
        Analyze(module, symbols, [module]);

    public static IReadOnlyList<Diagnostic> Analyze(
        ModuleDecl module, SymbolTable symbols, IReadOnlyList<ModuleDecl> allModules) => [];
}
