using System.Text;
using Trulic.Compiler.Analysis;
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
    public static string Emit(ShapeDecl shape, EmitContext? context = null) =>
        EmitCore(shape.Name, shape.Fields, shape.Transitions, context);

    /// <summary>
    /// Emits transition methods for an entity's transitions block.
    /// </summary>
    public static string Emit(EntityDecl entity, EmitContext? context = null) =>
        EmitCore(entity.Name, entity.Fields, entity.Transitions, context);

    private static string EmitCore(
        string declName,
        IReadOnlyList<FieldDecl> fields,
        TransitionsBlock? transitions,
        EmitContext? context)
    {
        if (transitions is null) return "";

        var sb = new StringBuilder();
        var trans = transitions;
        var statusField = trans.TargetField;

        // Derive the union type from the status field's declared type
        var statusFieldType = fields
            .FirstOrDefault(f => f.Name == statusField)?.Type.Name ?? statusField;

        // #415: the typed error channel — the block's single rejected domain
        // union (with an InvalidState variant injected), or the runtime
        // InvalidStateError when the block rejects nothing. Never `object`.
        var errorType = TransitionRejections.BlockErrorType(trans);

        foreach (var entry in trans.Entries)
        {
            EmitTransitionMethod(sb, declName, statusField, statusFieldType, errorType, entry, trans.Capabilities, context);
        }

        return sb.ToString();
    }

    private static void EmitTransitionMethod(
        StringBuilder sb,
        string shapeName,
        string statusField,
        string statusUnionType,
        string errorType,
        TransitionEntry entry,
        IReadOnlyList<string> capabilities,
        EmitContext? context)
    {
        // Build parameters: first is the shape, then transition params, then capabilities
        var parameters = new List<string> { $"{shapeName} self" };
        foreach (var p in entry.Params)
        {
            // #417: governance tags on the parameter emit the same attribute(s)
            // as the equivalent field tags, so parameter-level governance is as
            // introspectable as field-level governance.
            var tagAttrs = CommonEmitter.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            // #465: source spelling, keyword-escaped — matches how the guard /
            // with-update bodies reference the parameter (EmitIdentifier).
            // The EmitContext is threaded into ResolveType so a trait-typed
            // parameter resolves to its emitted interface (`Billable` →
            // `IBillable`), exactly as FunctionEmitter does — a raw trait name
            // is not a real C# type and would not compile.
            parameters.Add($"{tagAttrs}{CommonEmitter.ResolveType(p.Type, context)} {CommonEmitter.EscapeCSharpIdentifier(p.Name)}");
        }
        foreach (var cap in capabilities)
            parameters.Add(CommonEmitter.CapabilityParameter(cap));

        var paramStr = string.Join(", ", parameters);

        sb.AppendLine($"    public static Result<{shapeName}, {errorType}> {entry.Name}({paramStr})");
        sb.AppendLine("    {");
        // ADR-0011: capabilities are required host-supplied parameters; the
        // `with` updates and guards reference them directly, no default injected.
        sb.AppendLine($"        return self.{statusField} switch");
        sb.AppendLine("        {");

        foreach (var arrow in entry.Arrows)
        {
            // Qualify the target variant with the union type so the generated
            // C# can resolve it (e.g. OrderStatus.Confirmed, not just Confirmed).
            // If the target is already qualified (QualifiedIdentifierExpr) or is a call
            // on a qualified target, emit it as-is to avoid producing invalid names like
            // OrderStatus.OrderStatus.Confirmed.
            var target = QualifyTargetVariant(arrow.TargetVariant, statusUnionType);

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
                    updates.Add(ExpressionEmitter.BuildDeepWith("self", update.Path, value));
                }
            }
            var updatesStr = string.Join(", ", updates);

            foreach (var sourceVariant in arrow.SourceVariants)
            {
                if (arrow.Checks.Count > 0)
                {
                    // Emit one guard per `check ... rejects ...` clause as a
                    // right-associated ternary chain: the first failing check
                    // wins, and the update only runs once every check holds.
                    // Each `because` note stays next to the condition it explains.
                    sb.AppendLine($"            {CommonEmitter.VariantBackingType($"{statusUnionType}.{sourceVariant}")} =>");
                    foreach (var check in arrow.Checks)
                    {
                        var condition = ExpressionEmitter.Emit(check.Condition);
                        var rejection = ExpressionEmitter.Emit(check.RejectsExpr);

                        if (check.Because is not null)
                            sb.AppendLine($"                // {check.Because}");
                        sb.AppendLine($"                !({condition})");
                        sb.AppendLine($"                    ? Result.Error<{shapeName}, {errorType}>({rejection})");
                        sb.AppendLine("                    :");
                    }
                    sb.AppendLine($"                Result.Ok<{shapeName}, {errorType}>(self with {{ {updatesStr} }}),");
                }
                else
                {
                    sb.AppendLine($"            {CommonEmitter.VariantBackingType($"{statusUnionType}.{sourceVariant}")} => Result.Ok<{shapeName}, {errorType}>(self with {{ {updatesStr} }}),");
                }
            }
        }

        sb.AppendLine($"            _ => Result.Error<{shapeName}, {errorType}>({errorType}.InvalidState),");
        sb.AppendLine("        };");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// Qualifies a transition target variant with its union type only when needed.
    /// Plain identifiers (<c>Confirmed</c>) become <c>OrderStatus.Confirmed</c>. Call expressions
    /// with a plain identifier target (<c>Cancelled(reason)</c>) become
    /// <c>OrderStatus.Cancelled(reason)</c>. Already-qualified expressions
    /// (<c>OrderStatus.Confirmed</c>, <c>OrderStatus.Cancelled(reason)</c>) are emitted as-is.
    /// </summary>
    private static string QualifyTargetVariant(AstNode targetVariant, string statusUnionType)
    {
        return targetVariant switch
        {
            IdentifierExpr id => $"{statusUnionType}.{id.Name}",
            CallExpr { Target: IdentifierExpr id } call =>
                $"{statusUnionType}.{id.Name}({string.Join(", ", call.Arguments.Select(ExpressionEmitter.Emit))})",
            // Already qualified (QualifiedIdentifierExpr, CallExpr on a qualified target,
            // MemberAccessExpr, etc.) — emit verbatim.
            _ => ExpressionEmitter.Emit(targetVariant)
        };
    }

}
