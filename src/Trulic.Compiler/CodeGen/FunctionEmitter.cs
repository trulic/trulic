using System.Text;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Emits pure, contextual, and extern function declarations as static methods.
/// </summary>
public static class FunctionEmitter
{
    public static string Emit(FunctionDecl decl,
        IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        IReadOnlyDictionary<string, string>? inferredEmits = null,
        EmitContext? context = null)
    {
        var sb = new StringBuilder();
        var returnType = BuildReturnType(decl, inferredEmits, context, out var emitsType);
        var paramStr = string.Join(", ", BuildParameterList(decl, context));

        sb.Append(CommonEmitter.EmitFunctionXmlDoc(decl.Doc, decl.VerifyBlocks, indent: "    "));

        // Extern functions emit a partial-method *declaration* only (ADR-0005):
        // the library author supplies the body in a same-class partial bound via
        // the extern module's `impl "…"` clause, and the C# compiler enforces the
        // match (an unimplemented partial is a compile error). `public extern`
        // exports a host-callable wrapper; bare `extern` stays library-internal.
        if (decl.Kind == FunctionKind.Extern)
        {
            var access = decl.IsPublic ? "public" : "internal";
            sb.AppendLine($"    {access} static partial {returnType} {decl.Name}({paramStr});");
            return sb.ToString();
        }

        sb.AppendLine($"    public static {returnType} {decl.Name}({paramStr})");
        sb.AppendLine("    {");

        // Emit body
        EmitFunctionBody(sb, decl, "        ", rejectingFunctions, emitsType, context);

        sb.AppendLine("    }");
        return sb.ToString();
    }

    /// <summary>Emits a function in the context of a static class wrapper.</summary>
    public static string EmitStandalone(FunctionDecl decl,
        IReadOnlyDictionary<string, string>? inferredEmits = null,
        EmitContext? context = null)
    {
        var sb = new StringBuilder();
        var returnType = BuildReturnType(decl, inferredEmits, context, out var emitsType);
        var paramStr = string.Join(", ", BuildParameterList(decl, context));

        sb.Append(CommonEmitter.EmitFunctionXmlDoc(decl.Doc, decl.VerifyBlocks));
        sb.AppendLine($"public static {returnType} {decl.Name}({paramStr})");
        sb.AppendLine("{");

        EmitFunctionBody(sb, decl, "    ", emitsType: emitsType, context: context);

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Builds the C# parameter list for a function declaration, prefixing the
    /// first parameter with <c>this</c> when it is eligible for extension-method
    /// receiver emission, and appending nullable-optional capability params for
    /// contextual functions.
    /// </summary>
    private static List<string> BuildParameterList(FunctionDecl decl, EmitContext? context)
    {
        var parameters = new List<string>();
        var canHaveThis = decl.Kind != FunctionKind.Extern;
        var isFirstParam = true;
        foreach (var p in decl.Params)
        {
            var paramType = CommonEmitter.ResolveType(p.Type, context);
            var thisPrefix = isFirstParam && canHaveThis && IsEligibleForThisModifier(paramType)
                ? "this " : "";
            parameters.Add($"{thisPrefix}{paramType} {CommonEmitter.ToCamelCase(p.Name)}");
            isFirstParam = false;
        }

        // Contextual functions get capability parameters as nullable optionals
        if (decl.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in decl.Capabilities)
            {
                var capType = MapCapabilityType(cap);
                parameters.Add($"{capType} {CommonEmitter.ToCamelCase(cap)} = default");
            }
        }

        return parameters;
    }

    /// <summary>
    /// Builds the C# return type for a function. The intent-capable cases
    /// (function has any <c>emit</c>) wrap the result in <c>DomainOutcome&lt;T&gt;</c>.
    /// When the function also rejects, the wrap is <c>Result&lt;DomainOutcome&lt;T&gt;, E&gt;</c> —
    /// rejections are intent-free by construction.
    /// </summary>
    private static string BuildReturnType(
        FunctionDecl decl,
        IReadOnlyDictionary<string, string>? inferredEmits,
        EmitContext? context,
        out string? emitsType)
    {
        emitsType = inferredEmits is not null && inferredEmits.TryGetValue(decl.Name, out var et) ? et : null;
        var t = CommonEmitter.ResolveType(decl.ReturnType, context);
        if (emitsType is not null)
            t = $"DomainOutcome<{t}>";
        if (decl.Rejects is not null)
            t = $"Result<{t}, {CommonEmitter.ResolveType(decl.Rejects, context)}>";
        return t;
    }

    private static void EmitFunctionBody(StringBuilder sb, FunctionDecl decl,
        string indent = "        ", IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        string? emitsType = null, EmitContext? context = null)
    {
        // #42 branch instrumentation: enabled for any function with verify
        // blocks (a function under verification, where trace fingerprinting
        // matters). Reset the per-function ID counter so IDs are stable
        // 0-based per function, matching BranchSites.Enumerate's numbering.
        var trackBranches = decl.VerifyBlocks.Count > 0 && decl.Body is not null;
        ExpressionEmitter.SetBranchTrackingEnabled(trackBranches);
        if (trackBranches) ExpressionEmitter.ResetBranchCounter();

        try
        {
            EmitFunctionBodyCore(sb, decl, indent, rejectingFunctions, emitsType, context);
        }
        finally
        {
            ExpressionEmitter.SetBranchTrackingEnabled(false);
        }
    }

    private static void EmitFunctionBodyCore(StringBuilder sb, FunctionDecl decl,
        string indent, IReadOnlyDictionary<string, string>? rejectingFunctions,
        string? emitsType, EmitContext? context)
    {
        // Extern functions — emit placeholder for host-provided implementation
        if (decl.Kind == FunctionKind.Extern)
        {
            sb.AppendLine($"{indent}throw new NotImplementedException(\"Extern function '{decl.Name}' requires a host-provided implementation. Override this method in a partial class or register an implementation via dependency injection.\");");
            return;
        }

        // If function emits, declare the intents bag (typed as the marker
        // base, not the specific event union) so future intent kinds can
        // share the same list without changing this declaration. Reserved
        // identifier prefix `__` keeps it out of reach of user `let` bindings.
        if (emitsType is not null)
        {
            sb.AppendLine($"{indent}var __intents = new List<IDomainIntent>();");
        }

        string? resultReturnType = null;
        string? resultErrorType = null;
        if (decl.Rejects is not null)
        {
            resultReturnType = CommonEmitter.ResolveType(decl.ReturnType, context);
            resultErrorType = CommonEmitter.ResolveType(decl.Rejects, context);
        }

        // Emit precondition guards (check ... rejects ...) before the body.
        // For emit-capable rejecting functions the outer return type is
        // Result<DomainOutcome<T>, E> — guards must produce that shape, and
        // crucially must NOT include the intents bag (rejections are
        // intent-free by design).
        var guardReturnType = resultReturnType is not null && emitsType is not null
            ? $"DomainOutcome<{resultReturnType}>"
            : resultReturnType;
        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var rejectExpr = ExpressionEmitter.EmitResultError(check.RejectsExpr, guardReturnType, resultErrorType);
            sb.AppendLine($"{indent}if (!({condition}))");
            sb.AppendLine($"{indent}{{");
            if (resultReturnType is null)
            {
                // No rejects clause: EmitResultError returns a throw expression; emit it as a statement.
                sb.AppendLine($"{indent}    {rejectExpr};");
            }
            else
            {
                sb.AppendLine($"{indent}    return {rejectExpr};");
            }
            sb.AppendLine($"{indent}}}");
        }

        if (emitsType is not null)
        {
            // Wrap body in a local function whose return type matches the
            // pre-DomainOutcome shape — that way the inner code (which uses
            // `return` / `reject` over the unwrapped T or Result<T,E>) does
            // not need to know about the outer DomainOutcome wrapping.
            var innerReturnType = resultReturnType ?? CommonEmitter.ResolveType(decl.ReturnType, context);
            if (decl.Rejects is not null)
                innerReturnType = $"Result<{innerReturnType}, {CommonEmitter.ResolveType(decl.Rejects, context)}>";

            sb.AppendLine($"{indent}{innerReturnType} __Inner()");
            sb.AppendLine($"{indent}{{");
            sb.Append(ExpressionEmitter.EmitBlock(decl.Body!, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
            sb.AppendLine($"{indent}var __result = __Inner();");
            if (decl.Rejects is not null)
            {
                // Reject path drops intents entirely — atomic outbox commit
                // depends on intents only being observable when the function
                // succeeds.
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                var e = CommonEmitter.ResolveType(decl.Rejects, context);
                sb.AppendLine($"{indent}return __result.IsOk");
                sb.AppendLine($"{indent}    ? Result.Ok<DomainOutcome<{t}>, {e}>(new DomainOutcome<{t}>(__result.Value, __intents))");
                sb.AppendLine($"{indent}    : Result.Error<DomainOutcome<{t}>, {e}>(__result.Error);");
            }
            else
            {
                var t = CommonEmitter.ResolveType(decl.ReturnType, context);
                sb.AppendLine($"{indent}return new DomainOutcome<{t}>(__result, __intents);");
            }
        }
        else
        {
            sb.Append(ExpressionEmitter.EmitBlock(decl.Body!, indent, resultReturnType, resultErrorType, rejectingFunctions));
        }
    }

    private static string MapCapabilityType(string capability) => capability switch
    {
        "Moment" => "DateTimeOffset",
        "CauseId" => "Guid",
        // `ulong` matches IVerificationRunContext.Seed and VerifyEntry.LogicHash
        // (both ulong), so the runtime can forward ctx.Seed straight into
        // emitted contextual calls without an unsafe cast.
        "Seed" => "ulong",
        _ => "object"
    };

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="resolvedCSharpType"/> is eligible
    /// as an extension-method receiver (i.e. not a C# primitive or built-in type).
    /// </summary>
    private static bool IsEligibleForThisModifier(string resolvedCSharpType) => resolvedCSharpType switch
    {
        "int" or "decimal" or "string" or "bool"
            or "Guid" or "DateTimeOffset" or "DateOnly" or "TimeOnly"
            or "byte[]" => false,
        _ => true
    };
}
