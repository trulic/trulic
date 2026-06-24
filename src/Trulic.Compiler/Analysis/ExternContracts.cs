using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

internal static class ExternContracts
{
    private static readonly TypeRef ExternFaultType = TypeRef.Simple("ExternFault");

    internal static TypeRef? GetEffectiveRejects(FunctionDecl func)
    {
        if (func.Kind != FunctionKind.Extern)
            return func.Rejects;

        if (TryGetExternResultErrorType(func, out var errorType))
            return errorType;

        return ExternFaultType;
    }

    internal static bool ReturnsResult(FunctionDecl func) =>
        func.Rejects is not null || func.Kind == FunctionKind.Extern;

    internal static TypeRef GetSuccessType(FunctionDecl func)
    {
        if (TryGetExternResultTypeArgs(func, out var successType, out _))
            return successType;

        return func.ReturnType;
    }

    internal static bool InjectsUnexpectedVariant(FunctionDecl func, string errorTypeName) =>
        func.Kind == FunctionKind.Extern
        && TryGetExternResultErrorType(func, out var errorType)
        && string.Equals(errorType.Name, errorTypeName, StringComparison.Ordinal);

    internal static IReadOnlyList<UnionVariant> GetEffectiveErrorVariants(
        string errorTypeName,
        IReadOnlyList<UnionVariant> declaredVariants,
        IEnumerable<FunctionDecl> functions,
        bool injectInvalidState = false,
        bool injectInvalidInput = false)
    {
        var variants = declaredVariants.ToList();
        if (HasUnexpectedVariant(errorTypeName, functions)
            && !variants.Any(v => string.Equals(v.Name, "Unexpected", StringComparison.Ordinal)))
            variants.Add(BuildUnexpectedVariant());
        // #415: a union used as a transition rejection type gains an
        // InvalidState variant for the invalid-state fallback, mirroring the
        // extern Unexpected injection so the model, exhaustiveness, and docs
        // agree with the emitted code.
        if (injectInvalidState
            && !variants.Any(v => string.Equals(v.Name, "InvalidState", StringComparison.Ordinal)))
            variants.Add(BuildInvalidStateVariant());
        // A union used as an input-binding facade rejection type gains an
        // InvalidInput variant carrying the offending parameter name, so the
        // facade can report a validation failure on the same typed channel as
        // the function's own rejection rather than erasing it to `object`.
        if (injectInvalidInput
            && !variants.Any(v => string.Equals(v.Name, "InvalidInput", StringComparison.Ordinal)))
            variants.Add(BuildInvalidInputVariant());
        return variants;
    }

    internal static HashSet<string> GetEffectiveErrorVariantNames(
        string errorTypeName,
        IReadOnlyList<UnionVariant> declaredVariants,
        IEnumerable<FunctionDecl> functions,
        bool injectInvalidState = false,
        bool injectInvalidInput = false) =>
        [.. GetEffectiveErrorVariants(errorTypeName, declaredVariants, functions, injectInvalidState, injectInvalidInput).Select(v => v.Name)];

    internal static bool HasUnexpectedVariant(string errorTypeName, IEnumerable<FunctionDecl> functions) =>
        string.Equals(errorTypeName, ExternFaultType.Name, StringComparison.Ordinal)
        || functions.Any(func => InjectsUnexpectedVariant(func, errorTypeName));

    internal static bool TryGetExternResultErrorType(FunctionDecl func, out TypeRef errorType)
    {
        if (TryGetExternResultTypeArgs(func, out _, out errorType))
            return true;

        errorType = ExternFaultType;
        return false;
    }

    private static bool TryGetExternResultTypeArgs(FunctionDecl func, out TypeRef successType, out TypeRef errorType)
    {
        if (func.Kind == FunctionKind.Extern
            && func.ReturnType is { Name: "Result", TypeArgs: { Count: 2 } args })
        {
            successType = args[0];
            errorType = args[1];
            return true;
        }

        successType = func.ReturnType;
        errorType = ExternFaultType;
        return false;
    }

    private static UnionVariant BuildInvalidStateVariant() =>
        new(
            "InvalidState",
            [],
            null,
            new SourceLocation(0, 0));

    private static UnionVariant BuildInvalidInputVariant() =>
        new(
            "InvalidInput",
            [
                new FieldDecl("Parameter", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0))
            ],
            null,
            new SourceLocation(0, 0));

    private static UnionVariant BuildUnexpectedVariant() =>
        new(
            "Unexpected",
            [
                new FieldDecl("Extern", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0)),
                new FieldDecl("ExceptionType", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0)),
                new FieldDecl("Detail", TypeRef.Simple("String"), [], null, null, new SourceLocation(0, 0))
            ],
            null,
            new SourceLocation(0, 0));
}
