using System;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Trulic.Analyzers;

/// <summary>
/// Answers the one question every Trulic host-code rule asks: does this value
/// land in a declaration the Trulic source generator wrote?
/// <para>
/// The answer is derived, never enumerated. A call site is generated when the
/// symbol that receives the value was declared in a syntax tree the generator
/// produced, so a new generated construct — a shape, an entity, a capability
/// parameter — is covered on the day it is emitted.
/// </para>
/// </summary>
internal static class GeneratedCallSite
{
    /// <summary>
    /// Roslyn gives a generator's syntax trees the path
    /// <c>&lt;generator assembly&gt;/&lt;generator type full name&gt;/&lt;hint name&gt;</c>,
    /// so this directory segment is positive evidence that the Trulic generator
    /// produced a declaration. <c>GeneratedCallSiteTests.PathSegment_IsTheGeneratorTypeName</c>
    /// re-derives it from the generator type and fails if either side moves.
    /// </summary>
    internal const string GeneratorPathSegment = "Trulic.SourceGenerator.TrulicGenerator";

    private static readonly char[] PathSeparators = ['/', '\\'];

    /// <summary>
    /// The symbol a converted value is stored into: a parameter for a call or a
    /// construction, a property or field for an initializer or a <c>with</c>
    /// expression. Any other parent shape returns <see langword="null"/> — the
    /// destination cannot be determined positively, so the caller must decline.
    /// </summary>
    internal static ISymbol? ReceiverOf(IOperation? parent) => parent switch
    {
        IArgumentOperation argument => argument.Parameter,
        ISimpleAssignmentOperation { Target: IPropertyReferenceOperation property } => property.Property,
        ISimpleAssignmentOperation { Target: IFieldReferenceOperation field } => field.Field,
        _ => null,
    };

    /// <summary>
    /// True when <paramref name="symbol"/> is declared in generator output in
    /// this compilation. A symbol read from metadata carries no declaration to
    /// read, so it returns <see langword="false"/>: the generated code of a
    /// referenced assembly is invisible here, and a guess would over-fire.
    /// </summary>
    internal static bool IsGenerated(ISymbol symbol)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (HasGeneratorSegment(reference.SyntaxTree.FilePath))
                return true;
        }

        return false;
    }

    private static bool HasGeneratorSegment(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath))
            return false;

        foreach (var segment in filePath!.Split(PathSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(segment, GeneratorPathSegment, StringComparison.Ordinal))
                return true;
        }

        return false;
    }
}
