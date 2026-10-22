using System.Collections.Generic;
using System.Linq;
using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits projection declarations as reducer classes with <c>Initial</c>,
/// <c>Apply</c>, and <c>Replay</c>. A projection and its state shape share a
/// name by convention (see the language reference §3.14), so the reducer is
/// emitted as a separate <c><![CDATA[<Name>Projection]]></c> class to avoid
/// colliding with the state record.
/// <para>
/// A projection with no <c>rejects</c> contract folds totally: <c>Apply</c>
/// returns the state and <c>Replay</c> is the plain left fold. A projection
/// that declares one (#370) folds as <c>Result&lt;State, E&gt;</c> and
/// <c>Replay</c> SHORT-CIRCUITS on the first rejection — the events after it
/// are never applied, and the read model is not advanced.
/// </para>
/// </summary>
public static class ProjectionEmitter
{
    public static string Emit(ProjectionDecl decl) => Emit(decl, null);

    public static string Emit(
        ProjectionDecl decl, IReadOnlyDictionary<string, string>? rejectingFunctions)
    {
        if (decl is null) throw new System.ArgumentNullException(nameof(decl));

        var sb = new StringBuilder();
        var stateType = decl.Name;
        var className = EmittedTypeNames.ForProjection(decl.Name);
        var eventType = ExpressionEmitter.ResolveBaseType(decl.EventUnion);
        var errorType = decl.Rejects is null ? null : CommonEmitter.ResolveType(decl.Rejects);
        // The fold's step result: `State` when total, `Result<State, E>` when
        // the projection declares an error channel.
        var stepType = errorType is null ? stateType : $"{EmittedTypeNames.Result}<{stateType}, {errorType}>";

        sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
        sb.AppendLine($"public static class {className}");
        sb.AppendLine("{");

        // Initial state. The parser models `init { ... }` as a block whose
        // trailing expression is a ConstructExpr of the marker type `_Init`
        // carrying the field assignments; re-emit those as constructor
        // arguments of the state record.
        sb.AppendLine($"    public static {stateType} Initial => new {stateType}({EmitInitArgs(decl.Name, decl.InitBlock)});");
        sb.AppendLine();

        // Apply is a (state, event) -> state fold. It is emitted as a switch
        // *statement* rather than a switch expression because each handler
        // body is a statement block (it ends in `return`), which is not a
        // valid switch-expression arm.
        sb.AppendLine($"    public static {stepType} Apply({stateType} state, {eventType} @event)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (@event)");
        sb.AppendLine("        {");

        // Only a contract-bearing projection needs a success-return context:
        // its handler `return`s are wrapped as `Result.Ok<State, E>(…)`, so the
        // emitter has to know the success type to coerce the payload. A total
        // projection returns the state directly and never had that context —
        // leave it untouched rather than silently widening the no-contract path.
        var needsSuccessReturnType = errorType is not null;
        if (needsSuccessReturnType)
        {
            ExpressionEmitter.SetSuccessReturnType(TypeRef.Simple(stateType));
            ExpressionEmitter.SetRejectsSourceName(decl.Rejects!.Name);
        }
        try
        {
            foreach (var handler in decl.Handlers)
            {
                sb.AppendLine($"            case {CommonEmitter.VariantBackingType($"{eventType}.{handler.EventVariantName}")} {handler.BindingName}:");
                sb.AppendLine("            {");
                sb.Append(ExpressionEmitter.EmitBlock(
                    handler.Body, "                ",
                    errorType is null ? null : stateType,
                    errorType,
                    errorType is null ? null : rejectingFunctions));
                sb.AppendLine("            }");
            }
        }
        finally
        {
            if (needsSuccessReturnType)
            {
                ExpressionEmitter.SetSuccessReturnType(null);
                ExpressionEmitter.SetRejectsSourceName(null);
            }
        }

        sb.AppendLine("            default:");
        sb.AppendLine(errorType is null
            ? "                return state;"
            : $"                return {EmittedTypeNames.Result}.Ok<{stateType}, {errorType}>(state);");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine();

        EmitReplay(sb, stateType, eventType, errorType, stepType);

        sb.AppendLine("}");

        return sb.ToString();
    }

    /// <summary>
    /// The replay surface: fold a whole event sequence from a given state, and
    /// the <c>Initial</c>-seeded convenience overload. A rejecting projection's
    /// loop returns the first error verbatim and never applies the remaining
    /// events — the ratified short-circuit semantics (#370).
    /// </summary>
    private static void EmitReplay(
        StringBuilder sb, string stateType, string eventType, string? errorType, string stepType)
    {
        sb.AppendLine($"    public static {stepType} Replay({stateType} state, {EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events)");
        sb.AppendLine("    {");
        sb.AppendLine($"        if (events is null) throw new {EmittedFrameworkTypeNames.ArgumentNullException}(nameof(events));");
        sb.AppendLine($"        {stateType} __state = state;");
        sb.AppendLine($"        foreach ({eventType} __event in events)");
        sb.AppendLine("        {");
        if (errorType is null)
        {
            sb.AppendLine("            __state = Apply(__state, __event);");
            sb.AppendLine("        }");
            sb.AppendLine("        return __state;");
        }
        else
        {
            sb.AppendLine($"            {stepType} __step = Apply(__state, __event);");
            sb.AppendLine("            if (__step.IsError) return __step;");
            sb.AppendLine("            __state = __step.Value;");
            sb.AppendLine("        }");
            sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{stateType}, {errorType}>(__state);");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine($"    public static {stepType} Replay({EmittedFrameworkTypeNames.IEnumerable}<{eventType}> events) => Replay(Initial, events);");
    }

    private static string EmitInitArgs(string stateTypeName, Block initBlock)
    {
        if (initBlock.TrailingExpr is not ConstructExpr ctor)
            return "";
        return string.Join(", ", ctor.Assignments.Select(a =>
        {
            // #502: the init block constructs the state shape — coerce each
            // value to the state field's declared type (date/uuid string
            // literals, Bytes/typed list literals), like any construct.
            var fieldType = a.Path.Count == 1
                ? ExpressionEmitter.LookupFieldType(stateTypeName, a.Path[0])
                : null;
            return $"{string.Join(".", a.Path)}: {ExpressionEmitter.EmitCoerced(a.Value, fieldType)}";
        }));
    }
}
