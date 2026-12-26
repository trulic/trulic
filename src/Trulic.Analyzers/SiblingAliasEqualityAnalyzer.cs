using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Trulic.Analyzers;

/// <summary>
/// Refuses <c>==</c> and <c>!=</c> between two different Trulic aliases, as <c>TRULIC2093</c> does in a module. An alias
/// converts implicitly to its base type, so C# compares the two base values.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class SiblingAliasEqualityAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "TRULICA005";

    private const string AliasAttributeName = "Trulic.Runtime.Internal.TrulicAliasDefaultAttribute";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "Two different Trulic aliases are compared",
        messageFormat:
            "'{0}' and '{1}' are different Trulic aliases, so '{2}' compares only their base values. "
            + "Compare two values of one alias, or write '.Value' on both sides to compare the base values.",
        category: "Trulic",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "A Trulic alias keeps its own identity. An equal base value does not make a user id an order id.",
        helpLinkUri: "https://github.com/trulic/trulic/issues/1559");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var aliasAttribute = GeneratedCallSite.FindRuntimeAssembly(context.Compilation)
            ?.GetTypeByMetadataName(AliasAttributeName);
        if (aliasAttribute is null)
            return;

        context.RegisterOperationAction(
            operationContext => Analyze(operationContext, aliasAttribute),
            OperationKind.Binary);
    }

    private static void Analyze(OperationAnalysisContext context, INamedTypeSymbol aliasAttribute)
    {
        var comparison = (IBinaryOperation)context.Operation;
        if (comparison.OperatorKind is not (BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals))
            return;
        if (AliasOf(comparison.LeftOperand, aliasAttribute) is not { } left
            || AliasOf(comparison.RightOperand, aliasAttribute) is not { } right
            || Widens(left, right, aliasAttribute)
            || Widens(right, left, aliasAttribute))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            comparison.Syntax.GetLocation(),
            left.Name,
            right.Name,
            comparison.OperatorKind is BinaryOperatorKind.Equals ? "==" : "!="));
    }

    /// <summary>The alias an operand holds before C# converts it. An explicit cast or <c>.Value</c> states the base
    /// comparison, so it is not looked through.</summary>
    private static INamedTypeSymbol? AliasOf(IOperation operand, INamedTypeSymbol aliasAttribute)
    {
        while (operand is IConversionOperation { IsImplicit: true } conversion)
            operand = conversion.Operand;
        return AliasOf(operand.Type, aliasAttribute);
    }

    private static INamedTypeSymbol? AliasOf(ITypeSymbol? type, INamedTypeSymbol aliasAttribute)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        if (type is not INamedTypeSymbol { IsValueType: true } named)
            return null;
        foreach (var attribute in named.GetAttributes())
            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, aliasAttribute))
                return named;
        return null;
    }

    /// <summary>Whether <paramref name="from"/> is <paramref name="to"/>, or an alias of it through any number of aliases.</summary>
    private static bool Widens(INamedTypeSymbol from, INamedTypeSymbol to, INamedTypeSymbol aliasAttribute)
    {
        for (INamedTypeSymbol? step = from; step is not null; step = BaseAliasOf(step, aliasAttribute))
            if (SymbolEqualityComparer.Default.Equals(step, to))
                return true;
        return false;
    }

    private static INamedTypeSymbol? BaseAliasOf(INamedTypeSymbol alias, INamedTypeSymbol aliasAttribute)
    {
        foreach (var member in alias.GetMembers("Value"))
            if (member is IPropertySymbol { Type: var held })
                return AliasOf(held, aliasAttribute);
        return null;
    }
}
