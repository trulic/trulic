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
        IReadOnlyDictionary<string, string>? inferredEmits = null)
    {
        var sb = new StringBuilder();
        var returnType = CommonEmitter.ResolveType(decl.ReturnType);

        // Wrap return type in Result if function rejects
        if (decl.Rejects is not null)
        {
            var rejectsType = CommonEmitter.ResolveType(decl.Rejects);
            returnType = $"Result<{returnType}, {rejectsType}>";
        }

        // Wrap return type in tuple if function emits events (inferred from body)
        var emitsType = inferredEmits is not null && inferredEmits.TryGetValue(decl.Name, out var et) ? et : null;
        if (emitsType is not null)
        {
            returnType = $"({returnType} Result, IReadOnlyList<{emitsType}> Events)";
        }

        var paramStr = string.Join(", ", BuildParameterList(decl));

        sb.Append(CommonEmitter.EmitFunctionXmlDoc(decl.Doc, decl.VerifyBlocks, indent: "    "));
        sb.AppendLine($"    public static {returnType} {decl.Name}({paramStr})");
        sb.AppendLine("    {");

        // Emit body
        EmitFunctionBody(sb, decl, "        ", rejectingFunctions, emitsType);

        sb.AppendLine("    }");
        return sb.ToString();
    }

    /// <summary>Emits a function in the context of a static class wrapper.</summary>
    public static string EmitStandalone(FunctionDecl decl,
        IReadOnlyDictionary<string, string>? inferredEmits = null)
    {
        var sb = new StringBuilder();
        var returnType = CommonEmitter.ResolveType(decl.ReturnType);

        if (decl.Rejects is not null)
        {
            var rejectsType = CommonEmitter.ResolveType(decl.Rejects);
            returnType = $"Result<{returnType}, {rejectsType}>";
        }

        var emitsType = inferredEmits is not null && inferredEmits.TryGetValue(decl.Name, out var et) ? et : null;
        if (emitsType is not null)
        {
            returnType = $"({returnType} Result, IReadOnlyList<{emitsType}> Events)";
        }

        var paramStr = string.Join(", ", BuildParameterList(decl));

        sb.Append(CommonEmitter.EmitFunctionXmlDoc(decl.Doc, decl.VerifyBlocks));
        sb.AppendLine($"public static {returnType} {decl.Name}({paramStr})");
        sb.AppendLine("{");

        EmitFunctionBody(sb, decl, "    ", emitsType: emitsType);

        sb.AppendLine("}");
        return sb.ToString();
    }

    /// <summary>
    /// Builds the C# parameter list for a function declaration, prefixing the
    /// first parameter with <c>this</c> when it is eligible for extension-method
    /// receiver emission, and appending nullable-optional capability params for
    /// contextual functions.
    /// </summary>
    private static List<string> BuildParameterList(FunctionDecl decl)
    {
        var parameters = new List<string>();
        var canHaveThis = decl.Kind != FunctionKind.Extern;
        var isFirstParam = true;
        foreach (var p in decl.Params)
        {
            var paramType = CommonEmitter.ResolveType(p.Type);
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
                parameters.Add($"{capType}? {CommonEmitter.ToCamelCase(cap)} = null");
            }
        }

        return parameters;
    }

    private static void EmitFunctionBody(StringBuilder sb, FunctionDecl decl,
        string indent = "        ", IReadOnlyDictionary<string, string>? rejectingFunctions = null,
        string? emitsType = null)
    {
        // Extern functions — emit placeholder for host-provided implementation
        if (decl.Kind == FunctionKind.Extern)
        {
            sb.AppendLine($"{indent}throw new NotImplementedException(\"Extern function '{decl.Name}' requires a host-provided implementation. Override this method in a partial class or register an implementation via dependency injection.\");");
            return;
        }

        // If function emits events (inferred), declare the events list
        if (emitsType is not null)
        {
            sb.AppendLine($"{indent}var events = new List<{emitsType}>();");
        }

        string? resultReturnType = null;
        string? resultErrorType = null;
        if (decl.Rejects is not null)
        {
            resultReturnType = CommonEmitter.ResolveType(decl.ReturnType);
            resultErrorType = CommonEmitter.ResolveType(decl.Rejects);
        }

        // Emit precondition guards (check ... rejects ...) before the body
        foreach (var check in decl.Checks)
        {
            var condition = ExpressionEmitter.Emit(check.Condition);
            var rejectExpr = ExpressionEmitter.EmitResultError(check.RejectsExpr, resultReturnType, resultErrorType);
            sb.AppendLine($"{indent}if (!({condition}))");
            sb.AppendLine($"{indent}{{");
            if (resultReturnType is null)
            {
                // No rejects clause: EmitResultError returns a throw expression; emit it as a statement.
                sb.AppendLine($"{indent}    {rejectExpr};");
            }
            else
            {
                var guardReturn = emitsType is not null ? $"({rejectExpr}, events)" : rejectExpr;
                sb.AppendLine($"{indent}    return {guardReturn};");
            }
            sb.AppendLine($"{indent}}}");
        }

        if (emitsType is not null)
        {
            // Wrap body in a local function so all return paths remain intact
            var innerReturnType = resultReturnType ?? CommonEmitter.ResolveType(decl.ReturnType);
            if (decl.Rejects is not null)
                innerReturnType = $"Result<{innerReturnType}, {CommonEmitter.ResolveType(decl.Rejects)}>";

            sb.AppendLine($"{indent}{innerReturnType} __Inner()");
            sb.AppendLine($"{indent}{{");
            sb.Append(ExpressionEmitter.EmitBlock(decl.Body!, indent + "    ", resultReturnType, resultErrorType, rejectingFunctions));
            sb.AppendLine($"{indent}}}");
            sb.AppendLine();
            sb.AppendLine($"{indent}var __result = __Inner();");
            sb.AppendLine($"{indent}return (__result, events);");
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
        "Seed" => "long",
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
