using System.Text;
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
        if (shape.Transitions is null)
            return string.Empty;

        if (shape.Transitions.Entries.Count == 0 && shape.Transitions.Forbidden.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("stateDiagram-v2");

        // Emit all allowed transitions
        foreach (var entry in shape.Transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var targetName = arrow.TargetVariant switch
                {
                    IdentifierExpr id => id.Name,
                    QualifiedIdentifierExpr qid => qid.Parts[qid.Parts.Count - 1],
                    _ => "Unknown"
                };

                foreach (var source in arrow.SourceVariants)
                {
                    sb.Append($"    {source} --> {targetName}");
                    sb.AppendLine($" : {entry.Name}");
                }
            }
        }

        // Emit forbidden transitions with distinct styling
        foreach (var forbidden in shape.Transitions.Forbidden)
        {
            foreach (var source in forbidden.SourceVariants)
            {
                var label = forbidden.Because ?? "forbidden";
                sb.AppendLine($"    {source} --> {forbidden.TargetVariant} : {label}");
            }
        }

        return sb.ToString();
    }
}
