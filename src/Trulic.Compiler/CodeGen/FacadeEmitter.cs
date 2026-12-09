using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Naming;

namespace Trulic.Compiler.CodeGen;

public static class FacadeEmitter
{
    public static string? Emit(IReadOnlyList<FunctionDecl> functions, IReadOnlyList<TypeAliasDecl> typeAliases,
        string? functionsClassName = null, EmitContext? context = null,
        IReadOnlyDictionary<string, string>? inferredEmits = null, string? emittedNamespace = null) =>
        Emit(functions, typeAliases, functionsClassName, context, inferredEmits, emittedNamespace, new CodeGenSession());

    internal static string? Emit(IReadOnlyList<FunctionDecl> functions, IReadOnlyList<TypeAliasDecl> typeAliases,
        string? functionsClassName, EmitContext? context,
        IReadOnlyDictionary<string, string>? inferredEmits, string? emittedNamespace, CodeGenSession session)
    {
        // Build lookup of type alias → base type
        var aliasMap = new Dictionary<string, TypeAliasDecl>();
        foreach (var alias in typeAliases)
            aliasMap[alias.Name] = alias;

        var sb = new StringBuilder();
        var hasContent = false;

        foreach (var func in functions)
        {
            if (func.Kind == FunctionKind.Extern || !func.Visibility.EmitsPublic()) continue;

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
                sb.AppendLine(CommonEmitter.CoverageExclusionAttribute);
                sb.AppendLine($"public static class {facadeClassName}");
                sb.AppendLine("{");
                hasContent = true;
            }

            var emits = inferredEmits is not null && inferredEmits.ContainsKey(func.Name);
            EmitFacadeMethod(sb, func, aliasParams, aliasMap, functionsClassName, context, emits,
                emittedNamespace, session);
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
        EmitContext? context,
        bool emits,
        string? emittedNamespace,
        CodeGenSession session)
    {
        var parameters = new List<string>();
        foreach (var p in func.Params)
        {
            var tagAttrs = session.Common.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            var name = CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(p.Name));
            var paramType = aliasMap.TryGetValue(p.Type.Name, out var alias)
                ? session.Common.ResolveType(alias.BaseType, context)
                : session.Common.ResolveType(p.Type, context);
            parameters.Add($"{tagAttrs}{paramType} {name}");
        }

        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
                parameters.Add(CommonEmitter.CapabilityParameter(cap));
        }

        var returnType = session.Common.ResolveType(func.ReturnType, context);
        var successType = emits ? $"{EmittedTypeNames.DomainOutcome}<{returnType}>" : returnType;
        var hasValidatedAliasParam = aliasParams.Any(ap => ap.Alias.Checks.Count > 0);
        string errorType;
        if (func.Rejects is not null)
            errorType = hasValidatedAliasParam ? "object" : FunctionEmitter.ErrorTypeOf(session, func, context)!;
        else
            errorType = "string";
        var fullReturnType = $"{EmittedTypeNames.Result}<{successType}, {errorType}>";

        sb.AppendLine($"    public static {fullReturnType} {func.Name}({string.Join(", ", parameters)})");
        sb.AppendLine("    {");

        // Emit validation for each alias parameter
        foreach (var (param, alias) in aliasParams)
        {
            var varName = CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(param.Name));
            var typeName = alias.Name;
            var staticTypeName = emittedNamespace is null
                ? typeName
                : $"global::{emittedNamespace}.{typeName}";

            if (alias.Checks.Count > 0)
            {
                sb.AppendLine($"        if (!{staticTypeName}.Validate({varName}))");
                sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{successType}, {errorType}>(\"Invalid {typeName} for parameter '{varName}'\");");
            }
        }

        // Build the call args
        var callArgs = new List<string>();
        foreach (var p in func.Params)
        {
            var varName = CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(p.Name));
            if (aliasMap.ContainsKey(p.Type.Name))
                callArgs.Add($"new {p.Type.Name}({varName})");
            else
                callArgs.Add(varName);
        }

        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
                callArgs.Add(CSharpSpelling.CapabilityReference(cap));
        }

        var qualifiedName = functionsClassName is not null
            ? $"{functionsClassName}.{func.Name}"
            : func.Name;
        var callExpr = $"{qualifiedName}({string.Join(", ", callArgs)})";

        if (func.Rejects is not null)
        {
            sb.AppendLine($"        {FunctionEmitter.ReturnTypeOf(session, func, emits, context)} result = {callExpr};");
            sb.AppendLine("        if (result.IsError)");
            sb.AppendLine($"            return {EmittedTypeNames.Result}.Error<{successType}, {errorType}>(result.Error);");
            sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{successType}, {errorType}>(result.Value);");
        }
        else
        {
            // A non-rejecting emitting function returns DomainOutcome<T> directly.
            sb.AppendLine($"        return {EmittedTypeNames.Result}.Ok<{successType}, {errorType}>({callExpr});");
        }

        sb.AppendLine("    }");
        sb.AppendLine();
    }
}
