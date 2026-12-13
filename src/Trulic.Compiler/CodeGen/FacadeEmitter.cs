using Trulic.Compiler.Ast;
using Trulic.Compiler.CoreIr;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

/// <summary>Writes the input binding facades of a module's functions on an <see cref="IndentedCodeWriter"/>: one method
/// per public function that takes a type alias, which accepts the alias's base value, checks it, and calls the function.
/// Each function's parameters, in order, come from its <see cref="CoreFunction"/>; their types from the typed
/// declaration.</summary>
public static class FacadeEmitter
{
    public static string? Emit(IReadOnlyList<FunctionDecl> functions, IReadOnlyList<TypeAliasDecl> typeAliases,
        string? functionsClassName = null, EmitContext? context = null,
        IReadOnlyDictionary<string, string>? inferredEmits = null, string? emittedNamespace = null)
    {
        var session = CodeGenSession.ForDeclarations(null, [.. functions, .. typeAliases]);
        var module = session.Core!.Source;
        return Emit([.. module.DeclarationsOf<BoundFunctionDecl>()], [.. module.DeclarationsOf<BoundTypeAliasDecl>()],
            functionsClassName, context, inferredEmits, emittedNamespace, session);
    }

    internal static string? Emit(IReadOnlyList<BoundFunctionDecl> functions, IReadOnlyList<BoundTypeAliasDecl> typeAliases,
        string? functionsClassName, EmitContext? context,
        IReadOnlyDictionary<string, string>? inferredEmits, string? emittedNamespace, CodeGenSession session)
    {
        // Build lookup of type alias → base type
        var aliasMap = new Dictionary<string, BoundTypeAliasDecl>();
        foreach (var alias in typeAliases)
            aliasMap[alias.Name] = alias;

        var writer = new IndentedCodeWriter();
        var hasContent = false;

        foreach (var func in functions)
        {
            if (func.Kind == FunctionKind.Extern || !func.Visibility.EmitsPublic()) continue;

            // Check if any parameter uses a type alias
            var aliasParams = new List<(BoundParameter Param, BoundTypeAliasDecl Alias)>();
            foreach (var p in func.Parameters)
            {
                if (aliasMap.TryGetValue(p.Type.Head, out var alias))
                    aliasParams.Add((p, alias));
            }

            if (aliasParams.Count == 0) continue;

            if (!hasContent)
            {
                writer.WriteLine("/// <summary>");
                writer.WriteLine("/// Input binding facades — accept host primitives, validate, and call Trulic functions.");
                writer.WriteLine("/// </summary>");
                var facadeClassName = functionsClassName is not null
                    ? EmittedTypeNames.FacadeClass(functionsClassName)
                    : "Facade";
                writer.WriteLine(CommonEmitter.CoverageExclusionAttribute);
                writer.WriteLine($"public static class {facadeClassName}");
                writer.WriteLine("{");
                hasContent = true;
            }

            var emits = inferredEmits is not null && inferredEmits.ContainsKey(func.Name);
            using (writer.Indent())
                WriteFacadeMethod(writer, func, ParametersOf(session, func), aliasParams, aliasMap, functionsClassName, context, emits,
                    emittedNamespace, session);
        }

        if (hasContent)
            writer.WriteLine("}");

        return hasContent ? writer.ToString() : null;
    }

    /// <summary>The written parameters of <paramref name="func"/>, each paired with the parameter it lowers to.</summary>
    private static System.Collections.Immutable.ImmutableArray<BoundParameter> ParametersOf(CodeGenSession session, BoundFunctionDecl func)
    {
        _ = session.CoreDeclaration<CoreFunction>(func.Name);
        return session.Core!.DeclarationsOf<CoreFunction>().Any(core =>
                string.Equals(core.Name, func.Name, StringComparison.Ordinal)
                && core.Parameters.Select(parameter => parameter.SourceName).SequenceEqual(func.Parameters.Select(parameter => parameter.Name), StringComparer.Ordinal))
            ? func.Parameters
            : throw new InvalidOperationException($"the parameters of '{func.Name}' lower to other parameters");
    }

    private static void WriteFacadeMethod(
        IndentedCodeWriter writer,
        BoundFunctionDecl func,
        IReadOnlyList<BoundParameter> written,
        List<(BoundParameter Param, BoundTypeAliasDecl Alias)> aliasParams,
        Dictionary<string, BoundTypeAliasDecl> aliasMap,
        string? functionsClassName,
        EmitContext? context,
        bool emits,
        string? emittedNamespace,
        CodeGenSession session)
    {
        var parameters = new List<string>();
        foreach (var p in written)
        {
            var tagAttrs = session.Common.EmitParameterTagAttributes(p.Tags, context?.TagDecls);
            var name = CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(p.Name));
            var paramType = aliasMap.TryGetValue(p.Type.Head, out var alias)
                ? session.Common.ResolveType(alias.Base, context)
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
        var hasValidatedAliasParam = aliasParams.Any(ap => ap.Alias.Checks.Length > 0);
        string errorType;
        // The function emitter still reads the written function (#1651).
        if (func.Rejects.Length > 0)
            errorType = hasValidatedAliasParam ? "object" : FunctionEmitter.ErrorTypeOf(session, func.Written, context)!;
        else
            errorType = "string";
        var fullReturnType = $"{EmittedTypeNames.Result}<{successType}, {errorType}>";

        using (writer.Block($"public static {fullReturnType} {func.Name}({string.Join(", ", parameters)})"))
        {
            // Check each alias parameter.
            foreach (var (param, alias) in aliasParams)
            {
                var varName = CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(param.Name));
                var typeName = alias.Name;
                var staticTypeName = emittedNamespace is null
                    ? typeName
                    : $"global::{emittedNamespace}.{typeName}";

                if (alias.Checks.Length > 0)
                {
                    writer.WriteLine($"if (!{staticTypeName}.Validate({varName}))");
                    using (writer.Indent())
                        writer.WriteLine($"return {EmittedTypeNames.Result}.Error<{successType}, {errorType}>(\"Invalid {typeName} for parameter '{varName}'\");");
                }
            }

            var callArgs = new List<string>();
            foreach (var p in written)
            {
                var varName = CSharpSpelling.EscapeCSharpIdentifier(CSharpSpelling.ToCamelCase(p.Name));
                callArgs.Add(aliasMap.ContainsKey(p.Type.Head) ? $"new {p.Type.Head}({varName})" : varName);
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

            if (func.Rejects.Length > 0)
            {
                writer.WriteLine($"{FunctionEmitter.ReturnTypeOf(session, func.Written, emits, context)} result = {callExpr};");
                writer.WriteLine("if (result.IsError)");
                using (writer.Indent())
                    writer.WriteLine($"return {EmittedTypeNames.Result}.Error<{successType}, {errorType}>(result.Error);");
                writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{successType}, {errorType}>(result.Value);");
            }
            else
            {
                // A non-rejecting emitting function returns DomainOutcome<T> directly.
                writer.WriteLine($"return {EmittedTypeNames.Result}.Ok<{successType}, {errorType}>({callExpr});");
            }
        }
        writer.WriteLine();
    }
}
