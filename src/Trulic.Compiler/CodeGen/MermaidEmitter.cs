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
    public static string Emit(ShapeDecl shape, UnionDecl statusUnion) =>
        EmitCore(shape.Transitions, statusUnion);

    /// <summary>
    /// Emit a Mermaid stateDiagram-v2 for an entity's transitions.
    /// Returns empty string if the entity has no transitions.
    /// </summary>
    public static string Emit(EntityDecl entity, UnionDecl statusUnion) =>
        EmitCore(entity.Transitions, statusUnion);

    private static string EmitCore(TransitionsBlock? transitions, UnionDecl statusUnion)
    {
        // Reserved for future validation/labeling of states against the status union.
        _ = statusUnion;

        if (transitions is null)
            return string.Empty;

        if (transitions.Entries.Count == 0 && transitions.Forbidden.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("stateDiagram-v2");

        // Emit all allowed transitions
        foreach (var entry in transitions.Entries)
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
        var forbiddenIndex = 0;
        foreach (var forbidden in transitions.Forbidden)
        {
            foreach (var source in forbidden.SourceVariants)
            {
                var label = forbidden.Because ?? "forbidden";
                sb.AppendLine($"    {source} --> {forbidden.TargetVariant} : [forbidden] {label}");
                forbiddenIndex++;
            }
        }

        // Style forbidden edges as dashed red lines
        if (forbiddenIndex > 0)
        {
            // Calculate the offset: number of allowed transition edges
            var allowedEdgeCount = 0;
            foreach (var entry in transitions.Entries)
                foreach (var arrow in entry.Arrows)
                    allowedEdgeCount += arrow.SourceVariants.Count;

            for (var i = 0; i < forbiddenIndex; i++)
                sb.AppendLine($"    linkStyle {allowedEdgeCount + i} stroke:red,stroke-dasharray: 5 5");
        }

        return sb.ToString();
    }
}
