using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Generates input binding facade methods that accept host primitives,
/// validate them, and delegate to Trulic functions.
/// </summary>
public static class FacadeEmitter
{
    /// <summary>
    /// Emits a facade class for functions that have typed-alias parameters.
    /// Returns null if no facade is needed.
    /// </summary>
    public static string? Emit(IReadOnlyList<FunctionDecl> functions, IReadOnlyList<TypeAliasDecl> typeAliases,
        string? functionsClassName = null, EmitContext? context = null)
    {
        // Build lookup of type alias → base type
        var aliasMap = new Dictionary<string, TypeAliasDecl>();
        foreach (var alias in typeAliases)
            aliasMap[alias.Name] = alias;

        var sb = new StringBuilder();
        var hasContent = false;

        foreach (var func in functions)
        {
            // Skip extern functions (host-provided implementations)
            if (func.Kind == FunctionKind.Extern) continue;

            // Check if any parameter uses a type alias
            var aliasParams = new List<(ParamDecl Param, TypeAliasDecl Alias)>();
            foreach (var p in func.Params)
            {
                if (aliasMap.TryGetValue(p.Type.Name, out var alias))
                    aliasParams.Add((p, alias));
            }

            if (aliasParams.Count == 0) continue;

            if (!hasContent)
            {
                sb.AppendLine("/// <summary>");
                sb.AppendLine("/// Input binding facades — accept host primitives, validate, and call Trulic functions.");
                sb.AppendLine("/// </summary>");
                var facadeClassName = functionsClassName is not null
                    ? EmittedTypeNames.FacadeClass(functionsClassName)
                    : "Facade";
                sb.AppendLine($"public static class {facadeClassName}");
                sb.AppendLine("{");
                hasContent = true;
            }

            EmitFacadeMethod(sb, func, aliasParams, aliasMap, functionsClassName, context);
        }

        if (hasContent)
            sb.AppendLine("}");

        return hasContent ? sb.ToString() : null;
    }

    private static void EmitFacadeMethod(
        StringBuilder sb,
        FunctionDecl func,
        List<(ParamDecl Param, TypeAliasDecl Alias)> aliasParams,
        Dictionary<string, TypeAliasDecl> aliasMap,
        string? functionsClassName,
        EmitContext? context)
    {
        // Build parameter list — replace alias types with their base types
        var parameters = new List<string>();
        foreach (var p in func.Params)
        {
            if (aliasMap.TryGetValue(p.Type.Name, out var alias))
            {
                var baseType = CommonEmitter.ResolveType(alias.BaseType, context);
                parameters.Add($"{baseType} {CommonEmitter.ToCamelCase(p.Name)}");
            }
            else
            {
                var paramType = CommonEmitter.ResolveType(p.Type, context);
                parameters.Add($"{paramType} {CommonEmitter.ToCamelCase(p.Name)}");
            }
        }

        // Add capability params for contextual functions as nullable optionals
        // (#414); the value flows through to the underlying function, which
        // injects the runtime default when it is null.
        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
                parameters.Add(CommonEmitter.CapabilityParameter(cap));
        }

        // Error type: when the function rejects a domain union, the facade
        // returns that same union (a validation failure is reported as its
        // injected `InvalidInput` variant) rather than erasing the channel to
        // `object`. A non-rejecting function's facade has only validation
        // failures, carried as `string`.
        var returnType = CommonEmitter.ResolveType(func.ReturnType, context);
        var rejectsType = func.Rejects is not null ? CommonEmitter.ResolveType(func.Rejects, context) : null;
        var errorType = rejectsType ?? "string";
        var fullReturnType = $"Result<{returnType}, {errorType}>";

        sb.AppendLine($"    public static {fullReturnType} {func.Name}({string.Join(", ", parameters)})");
        sb.AppendLine("    {");

        // Emit validation for each alias parameter
        foreach (var (param, alias) in aliasParams)
        {
            var varName = CommonEmitter.ToCamelCase(param.Name);
            var typeName = alias.Name;

            if (alias.Checks.Count > 0)
            {
                // A validation failure rides the same typed channel: the
                // union's injected InvalidInput variant names the bad parameter
                // when the function rejects, otherwise a plain string message.
                var errorValue = rejectsType is not null
                    ? $"{rejectsType}.{FacadeRejections.InjectedVariantName}(\"{varName}\")"
                    : $"\"Invalid {typeName} for parameter '{varName}'\"";
                sb.AppendLine($"        if (!{typeName}.Validate({varName}))");
                sb.AppendLine($"            return Result.Error<{returnType}, {errorType}>({errorValue});");
            }
        }

        // Build the call args
        var callArgs = new List<string>();
        foreach (var p in func.Params)
        {
            var varName = CommonEmitter.ToCamelCase(p.Name);
            if (aliasMap.ContainsKey(p.Type.Name))
                callArgs.Add($"new {p.Type.Name}({varName})");
            else
                callArgs.Add(varName);
        }

        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
                callArgs.Add(CommonEmitter.ToCamelCase(cap));
        }

        var qualifiedName = functionsClassName is not null
            ? $"{functionsClassName}.{func.Name}"
            : func.Name;
        var callExpr = $"{qualifiedName}({string.Join(", ", callArgs)})";

        if (func.Rejects is not null)
        {
            sb.AppendLine($"        var result = {callExpr};");
            sb.AppendLine("        if (result.IsError)");
            sb.AppendLine($"            return Result.Error<{returnType}, {errorType}>(result.Error);");
            sb.AppendLine($"        return Result.Ok<{returnType}, {errorType}>(result.Value);");
        }
        else
        {
            sb.AppendLine($"        return Result.Ok<{returnType}, {errorType}>({callExpr});");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }
}
