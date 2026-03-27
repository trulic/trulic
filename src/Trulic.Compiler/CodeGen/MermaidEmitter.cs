using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits Mermaid.js state diagrams from transition blocks.
/// v0.4: state diagram visualization with forbidden paths.
/// </summary>
public static class MermaidEmitter
{
    /// <summary>
    /// Emit a Mermaid stateDiagram-v2 for a shape's transitions.
    /// Returns empty string if the shape has no transitions.
    /// </summary>
    public static string Emit(ShapeDecl shape, UnionDecl statusUnion)
    {
        // TODO: Phase 2 implementation
        return string.Empty;
    }
}
