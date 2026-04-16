using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Result of a Mermaid diagram emission: the rendered diagram text and any
/// diagnostics produced during validation (e.g. unknown transition states).
/// </summary>
public record MermaidResult(string Diagram, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Emits Mermaid.js state diagrams from transition blocks.
/// v0.4: state diagram visualization with forbidden paths.
/// </summary>
public static class MermaidEmitter
{
    /// <summary>
    /// Emit a Mermaid stateDiagram-v2 for a shape's transitions.
    /// Returns an empty diagram if the shape has no transitions.
    /// </summary>
    public static MermaidResult Emit(ShapeDecl shape, UnionDecl statusUnion) =>
        EmitCore(shape.Transitions, statusUnion);

    /// <summary>
    /// Emit a Mermaid stateDiagram-v2 for an entity's transitions.
    /// Returns an empty diagram if the entity has no transitions.
    /// </summary>
    public static MermaidResult Emit(EntityDecl entity, UnionDecl statusUnion) =>
        EmitCore(entity.Transitions, statusUnion);

    private static MermaidResult EmitCore(TransitionsBlock? transitions, UnionDecl statusUnion)
    {
        if (transitions is null)
            return new MermaidResult(string.Empty, []);

        if (transitions.Entries.Count == 0 && transitions.Forbidden.Count == 0)
            return new MermaidResult(string.Empty, []);

        var validVariants = new HashSet<string>();
        foreach (var variant in statusUnion.Variants)
            validVariants.Add(variant.Name);

        // When the union is a placeholder (no variants), skip validation to
        // avoid spurious warnings. This happens when callers synthesize a
        // fallback union because the real status union isn't in scope.
        var validate = validVariants.Count > 0;

        var diagnostics = new List<Diagnostic>();

        var sb = new StringBuilder();
        sb.AppendLine("stateDiagram-v2");

        // Declare every union variant so disconnected states appear as isolated nodes.
        foreach (var variant in statusUnion.Variants)
            sb.AppendLine($"    state {variant.Name}");

        // Emit all allowed transitions
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var targetName = CommonEmitter.ResolveVariantName(arrow.TargetVariant);

                if (validate)
                    ValidateState(targetName, "target", statusUnion.Name, arrow.Location, diagnostics);

                foreach (var source in arrow.SourceVariants)
                {
                    if (validate)
                        ValidateState(source, "source", statusUnion.Name, arrow.Location, diagnostics);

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
                if (validate)
                {
                    ValidateState(source, "source", statusUnion.Name, forbidden.Location, diagnostics);
                    ValidateState(forbidden.TargetVariant, "target", statusUnion.Name, forbidden.Location, diagnostics);
                }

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

        return new MermaidResult(sb.ToString(), diagnostics);

        void ValidateState(string name, string role, string unionName, SourceLocation location, List<Diagnostic> diags)
        {
            if (!validVariants.Contains(name))
                diags.Add(new Diagnostic(
                    DiagnosticCodes.UnknownTransitionState,
                    $"Transition {role} '{name}' is not a variant of union '{unionName}'.",
                    DiagnosticSeverity.Warning,
                    location));
        }
    }
}
