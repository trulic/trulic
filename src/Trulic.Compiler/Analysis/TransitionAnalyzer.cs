using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Checks that transition blocks cover all variants of the target union type.
/// Emits warnings for uncovered variants.
/// </summary>
public static class TransitionAnalyzer
{
    public static IReadOnlyList<Diagnostic> CheckExhaustiveness(
        ShapeDecl shape, SymbolTable symbols)
    {
        var diagnostics = new List<Diagnostic>();

        if (shape.Transitions is null)
            return diagnostics;

        var transitions = shape.Transitions;

        // Find the field type for the transition target
        var targetField = shape.Fields
            .FirstOrDefault(f => f.Name == transitions.TargetField);

        if (targetField is null)
            return diagnostics;

        // Resolve the union type
        var entry = symbols.ResolveType(targetField.Type.Name);
        if (entry?.Declaration is not UnionDecl unionDecl)
            return diagnostics;

        // Collect all declared variants
        var allVariants = new HashSet<string>(
            unionDecl.Variants.Select(v => v.Name));

        // Collect all source variants used in transition arrows
        var coveredVariants = new HashSet<string>();
        foreach (var transitionEntry in transitions.Entries)
        {
            foreach (var arrow in transitionEntry.Arrows)
            {
                foreach (var source in arrow.SourceVariants)
                    coveredVariants.Add(source);
            }
        }

        // Warn about uncovered variants
        foreach (var variant in allVariants)
        {
            if (!coveredVariants.Contains(variant))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.TransitionNotExhaustive,
                    $"Transition on '{transitions.TargetField}' in shape '{shape.Name}' does not cover variant '{variant}'",
                    DiagnosticSeverity.Warning,
                    transitions.Location));
            }
        }

        return diagnostics;
    }
}
