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
    /// <para>
    /// The walk first steps out of the expressions that only choose between
    /// values. A conditional, a switch expression and a null-coalescing
    /// expression are all target-typed, so the conversion sits BELOW them and
    /// the destination is the one the whole expression feeds.
    /// </para>
    /// </summary>
    internal static ISymbol? ReceiverOf(IOperation? parent, ITypeSymbol carried)
    {
        var destination = parent;
        while (IsTransparent(destination, carried))
            destination = destination!.Parent;

        return destination switch
        {
            IArgumentOperation argument => argument.Parameter,
            ISimpleAssignmentOperation { Target: IPropertyReferenceOperation property } => property.Property,
            ISimpleAssignmentOperation { Target: IFieldReferenceOperation field } => field.Field,
            _ => null,
        };
    }

    /// <summary>
    /// True for an expression that passes one of its operands through unchanged.
    /// <paramref name="carried"/> bounds the walk: an <c>if</c> STATEMENT is also
    /// a conditional operation and carries no type, and an enclosing expression
    /// that no longer yields the instant is no longer carrying this value. A
    /// switch arm holds the value for the switch expression above it, which is
    /// where the type is checked.
    /// </summary>
    private static bool IsTransparent(IOperation? operation, ITypeSymbol carried) => operation switch
    {
        ISwitchExpressionArmOperation => true,
        IConditionalOperation or ISwitchExpressionOperation or ICoalesceOperation =>
            SymbolEqualityComparer.Default.Equals(operation.Type, carried),
        _ => false,
    };

    internal const string GeneratedAttributeMetadataName = "Trulic.Runtime.Internal.TrulicGeneratedAttribute";

    /// <summary>
    /// Finds the referenced <c>Trulic.Runtime</c> assembly, including when it arrives transitively
    /// through a compiled domain library (#1775), without matching user-defined types in the host assembly.
    /// </summary>
    internal static IAssemblySymbol? FindRuntimeAssembly(Compilation compilation)
    {
        var visited = new System.Collections.Generic.HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
        var queue = new System.Collections.Generic.Queue<IAssemblySymbol>();
        foreach (var referenced in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (visited.Add(referenced))
                queue.Enqueue(referenced);
        }
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (string.Equals(current.Identity.Name, "Trulic.Runtime", StringComparison.Ordinal))
                return current;
            foreach (var module in current.Modules)
            {
                foreach (var next in module.ReferencedAssemblySymbols)
                {
                    if (visited.Add(next))
                        queue.Enqueue(next);
                }
            }
        }
        return null;
    }

    /// <summary>
    /// True when <paramref name="symbol"/> was emitted by the Trulic compiler — either in
    /// generator output in the current compilation, or in a referenced assembly marked with
    /// <c>Trulic.Runtime.Internal.TrulicGeneratedAttribute</c> (#1775).
    /// </summary>
    internal static bool IsGenerated(ISymbol symbol, INamedTypeSymbol? generatedAttribute = null)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (HasGeneratorSegment(reference.SyntaxTree.FilePath))
                return true;
        }

        for (ISymbol? current = symbol; current is not null; current = current.ContainingType)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (IsGeneratedAttribute(attribute.AttributeClass, generatedAttribute))
                    return true;
            }
        }

        return false;
    }

    private static bool IsGeneratedAttribute(INamedTypeSymbol? candidate, INamedTypeSymbol? expected)
    {
        if (candidate is null)
            return false;
        if (expected is not null)
            return SymbolEqualityComparer.Default.Equals(candidate, expected);
        return string.Equals(candidate.Name, "TrulicGeneratedAttribute", StringComparison.Ordinal)
            && string.Equals(candidate.ContainingNamespace?.ToDisplayString(), "Trulic.Runtime.Internal", StringComparison.Ordinal)
            && string.Equals(candidate.ContainingAssembly?.Identity.Name, "Trulic.Runtime", StringComparison.Ordinal);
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
