using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits structured JSON documentation from analyzed modules.
/// v0.4: living documentation for governance tools.
/// </summary>
public static class DocumentationJsonEmitter
{
    /// <summary>
    /// Emit JSON documentation for the given modules.
    /// </summary>
    public static string Emit(IReadOnlyList<ModuleDecl> modules, AnalysisResult result)
    {
        // TODO: Phase 4 implementation
        return "{}";
    }
}
