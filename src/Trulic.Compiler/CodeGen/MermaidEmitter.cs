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

    /// <summary>
    /// Resolves the declared union that a transitions block targets by looking up
    /// the field named <see cref="TransitionsBlock.TargetField"/> on <paramref name="fields"/>,
    /// then finding the union whose name matches that field's type. Returns an
    /// empty-variants placeholder when the union cannot be resolved (e.g. it lives
    /// in an unreferenced module) so the emitter can still produce a diagram
    /// without spurious validation warnings.
    /// </summary>
    public static UnionDecl ResolveStatusUnion(
        TransitionsBlock transitions,
        IReadOnlyList<FieldDecl> fields,
        IReadOnlyList<UnionDecl> candidateUnions)
    {
        foreach (var field in fields)
        {
            if (!string.Equals(field.Name, transitions.TargetField, StringComparison.Ordinal))
                continue;

            var typeName = field.Type.Name;
            foreach (var union in candidateUnions)
                if (string.Equals(union.Name, typeName, StringComparison.Ordinal))
                    return union;

            break;
        }

        return new UnionDecl("__unknown__", Array.Empty<string>(), Array.Empty<UnionVariant>(), null, transitions.Location);
    }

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
            // Validate the target once per forbidden entry — not inside the
            // inner source loop, which would report the same target repeatedly.
            if (validate)
                ValidateState(forbidden.TargetVariant, "target", statusUnion.Name, forbidden.Location, diagnostics);

            foreach (var source in forbidden.SourceVariants)
            {
                if (validate)
                    ValidateState(source, "source", statusUnion.Name, forbidden.Location, diagnostics);

                var label = SanitizeLabel(forbidden.Because ?? "forbidden");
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

        // Forbidden-edge labels come from user/AI-authored `because` strings, which
        // are interpolated raw into a Mermaid edge inside a ```mermaid fence (#503).
        // A newline breaks the diagram; a raw newline + closing fence + heading
        // injects arbitrary markdown into the committed docs/generated/** artifact.
        // Collapse every control character (newlines, CR, tabs) to a single space
        // and neutralize backticks so neither the diagram nor the enclosing fence
        // can be escaped. Mermaid state-diagram labels are free text to end-of-line,
        // so a single-line, backtick-free label always renders as intended.
        static string SanitizeLabel(string label)
        {
            var result = new StringBuilder(label.Length);
            foreach (var c in label)
            {
                switch (c)
                {
                    case '\r':
                        break; // drop carriage returns outright
                    case '`':
                        result.Append('\''); // backtick -> prime: cannot close the fence
                        break;
                    default:
                        result.Append(char.IsControl(c) ? ' ' : c);
                        break;
                }
            }
            return result.ToString();
        }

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
