using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits transition methods for shapes with state machines.
/// V0.1: generates methods that check current state, apply updates, and return errors for invalid states.
/// </summary>
public static class TransitionEmitter
{
    /// <summary>
    /// Emits transition methods for a shape's transitions block.
    /// These are generated as static methods that take the shape and return a Result.
    /// </summary>
    public static string Emit(ShapeDecl shape) =>
        EmitCore(shape.Name, shape.Fields, shape.Transitions);

    /// <summary>
    /// Emits transition methods for an entity's transitions block.
    /// </summary>
    public static string Emit(EntityDecl entity) =>
        EmitCore(entity.Name, entity.Fields, entity.Transitions);

    private static string EmitCore(
        string declName,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions)
    {
        if (transitions is null) return "";

        var sb = new StringBuilder();
        var trans = transitions;
        var statusField = trans.TargetField;

        // Derive the union type from the status field's declared type
        var statusFieldType = fields
            .FirstOrDefault(f => f.Name == statusField)?.Type.Name ?? statusField;

        foreach (var entry in trans.Entries)
        {
            EmitTransitionMethod(sb, declName, statusField, statusFieldType, entry, trans.Capabilities);
        }

        return sb.ToString();
    }

    private static void EmitTransitionMethod(
        StringBuilder sb,
        string shapeName,
        string statusField,
        string statusUnionType,
        TransitionEntry entry,
        IReadOnlyList<string> capabilities)
    {
        // Build parameters: first is the shape, then transition params, then capabilities
        var parameters = new List<string> { $"{shapeName} self" };
        foreach (var p in entry.Params)
        {
            parameters.Add($"{CommonEmitter.ResolveType(p.Type)} {CommonEmitter.ToCamelCase(p.Name)}");
        }
        foreach (var cap in capabilities)
        {
            var capType = MapCapabilityType(cap);
            parameters.Add($"{capType}? {CommonEmitter.ToCamelCase(cap)} = null");
        }

        var paramStr = string.Join(", ", parameters);

        sb.AppendLine($"    public static Result<{shapeName}, object> {entry.Name}({paramStr})");
        sb.AppendLine("    {");
        sb.AppendLine($"        return self.{statusField} switch");
        sb.AppendLine("        {");

        foreach (var arrow in entry.Arrows)
        {
            // Qualify the target variant with the union type so the generated
            // C# can resolve it (e.g. OrderStatus.Confirmed, not just Confirmed).
            var targetExpr = ExpressionEmitter.Emit(arrow.TargetVariant);
            var target = $"{statusUnionType}.{targetExpr}";

            // Build with-expression updates
            var updates = new List<string> { $"{statusField} = {target}" };
            foreach (var update in arrow.WithUpdates)
            {
                var value = ExpressionEmitter.Emit(update.Value);
                if (update.Path.Count == 1)
                {
                    updates.Add($"{update.Path[0]} = {value}");
                }
                else
                {
                    updates.Add($"{update.Path[0]} = self.{update.Path[0]} with {{ {update.Path[1]} = {value} }}");
                }
            }
            var updatesStr = string.Join(", ", updates);

            foreach (var sourceVariant in arrow.SourceVariants)
            {
                if (arrow.Checks.Count > 0)
                {
                    var check = arrow.Checks[0];
                    var condition = ExpressionEmitter.Emit(check.Condition);
                    var rejection = ExpressionEmitter.Emit(check.RejectsExpr);

                    if (check.Because is not null)
                        sb.AppendLine($"            // {check.Because}");

                    sb.AppendLine($"            {statusUnionType}.{sourceVariant}_ => !({condition})");
                    sb.AppendLine($"                ? Result.Error<{shapeName}, object>((object){rejection})");
                    sb.AppendLine($"                : Result.Ok<{shapeName}, object>(self with {{ {updatesStr} }}),");
                }
                else
                {
                    sb.AppendLine($"            {statusUnionType}.{sourceVariant}_ => Result.Ok<{shapeName}, object>(self with {{ {updatesStr} }}),");
                }
            }
        }

        sb.AppendLine($"            _ => Result.Error<{shapeName}, object>((object)\"Invalid state transition\"),");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static string MapCapabilityType(string capability) => capability switch
    {
        "Moment" => "DateTimeOffset",
        "CauseId" => "Guid",
        "Seed" => "long",
        _ => "object"
    };
}
