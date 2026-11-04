using System.Text;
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
    /// <param name="inferredEmits">
    /// The module's function-name → inferred-emit-type map (see
    /// <see cref="Analysis.IntentInferrer.InferEmits"/>). A function present in
    /// this map returns <c>DomainOutcome&lt;T&gt;</c> (or
    /// <c>Result&lt;DomainOutcome&lt;T&gt;, E&gt;</c> when it also rejects), so the
    /// facade's success payload — and every <c>Result&lt;…&gt;</c> the facade
    /// constructs — must carry <c>DomainOutcome&lt;T&gt;</c>, not the bare
    /// <c>T</c>. When null (single-emitter tests) every function is treated as
    /// non-emitting.
    /// </param>
    /// <param name="emittedNamespace">The resolved namespace that owns local
    /// alias types. Production emission supplies it so facade methods cannot
    /// shadow static alias members.</param>
    public static string? Emit(IReadOnlyList<FunctionDecl> functions, IReadOnlyList<TypeAliasDecl> typeAliases,
        string? functionsClassName = null, EmitContext? context = null,
        IReadOnlyDictionary<string, string>? inferredEmits = null, string? emittedNamespace = null)
    {
        // Build lookup of type alias → base type
        var aliasMap = new Dictionary<string, TypeAliasDecl>();
        foreach (var alias in typeAliases)
            aliasMap[alias.Name] = alias;

        var sb = new StringBuilder();
        var hasContent = false;

        foreach (var func in functions)
        {
            // Skip extern functions (host-provided implementations), and a
            // private function, which the host does not call (#1247).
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
                emittedNamespace);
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
        string? emittedNamespace)
    {
        // Build parameter list — replace alias types with their base types.
        // #417: the facade is the public boundary surface hosts reflect over, so
        // governance tags on the parameter must carry through here too — even
        // though the facade parameter is primitive-bound (e.g. `string`/`decimal`).
        var parameters = new List<string>();
        foreach (var p in func.Params)
        {
            var tagAttrs = CommonEmitter.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            var name = CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(p.Name));
            var paramType = aliasMap.TryGetValue(p.Type.Name, out var alias)
                ? CommonEmitter.ResolveType(alias.BaseType, context)
                : CommonEmitter.ResolveType(p.Type, context);
            parameters.Add($"{tagAttrs}{paramType} {name}");
        }

        // Add capability params for contextual functions as required,
        // non-nullable host-supplied arguments (ADR-0011); the value flows
        // through to the underlying function unchanged.
        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
                parameters.Add(CommonEmitter.CapabilityParameter(cap));
        }

        // Error channel:
        //  * rejects U, no validatable alias param → the only error source is the
        //    function's own rejection, so ride its typed `U` channel directly.
        //  * rejects U *and* a validated alias param → two heterogeneous error
        //    sources (an input-validation string and the domain rejection `U`),
        //    so the channel stays `object`. Typing it would mean injecting a
        //    facade-validation variant into `U`, which would pollute `U` for
        //    every non-facade consumer's exhaustive matches — see #452 discussion.
        //  * no rejects → validation-only errors, carried as `string`.
        var returnType = CommonEmitter.ResolveType(func.ReturnType, context);
        // An emitting function returns DomainOutcome<T> (result + intents), so the
        // facade's success payload is that whole outcome — the host commits the
        // intents alongside the result (outbox). This is the type carried through
        // every Result<…> the facade constructs, including the validation-failure
        // early returns; the bare T never appears in a facade success position.
        var successType = emits ? $"{EmittedTypeNames.DomainOutcome}<{returnType}>" : returnType;
        var hasValidatedAliasParam = aliasParams.Any(ap => ap.Alias.Checks.Count > 0);
        string errorType;
        if (func.Rejects is not null)
            errorType = hasValidatedAliasParam ? "object" : FunctionEmitter.ErrorTypeOf(func, context)!;
        else
            errorType = "string";
        var fullReturnType = $"{EmittedTypeNames.Result}<{successType}, {errorType}>";

        sb.AppendLine($"    public static {fullReturnType} {func.Name}({string.Join(", ", parameters)})");
        sb.AppendLine("    {");

        // Emit validation for each alias parameter
        foreach (var (param, alias) in aliasParams)
        {
            var varName = CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(param.Name));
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
            var varName = CommonEmitter.EscapeCSharpIdentifier(CommonEmitter.ToCamelCase(p.Name));
            if (aliasMap.ContainsKey(p.Type.Name))
                callArgs.Add($"new {p.Type.Name}({varName})");
            else
                callArgs.Add(varName);
        }

        if (func.Kind == FunctionKind.Contextual)
        {
            foreach (var cap in func.Capabilities)
                callArgs.Add(CommonEmitter.CapabilityReference(cap));
        }

        var qualifiedName = functionsClassName is not null
            ? $"{functionsClassName}.{func.Name}"
            : func.Name;
        var callExpr = $"{qualifiedName}({string.Join(", ", callArgs)})";

        if (func.Rejects is not null)
        {
            // A rejecting emitting function returns Result<DomainOutcome<T>, E>, so
            // result.Value is already the DomainOutcome<T> the facade re-wraps.
            sb.AppendLine($"        {FunctionEmitter.ReturnTypeOf(func, emits, context)} result = {callExpr};");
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
