using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Trulic.Analyzers;

/// <summary>
/// Diagnoses explicit C# default expressions (<c>default(T)</c>, target-typed <c>default</c>,
/// <c>new T()</c>, and target-typed <c>new()</c>) on constrained Trulic alias structs using the
/// default classification published in <c>TrulicAliasDefaultAttribute</c> (#1560, #1760, #1775).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AliasDefaultAnalyzer : DiagnosticAnalyzer
{
    public const string InvalidDefaultDiagnosticId = "TRULICA003";
    public const string UnknownDefaultDiagnosticId = "TRULICA004";

    private const string AliasDefaultAttributeName = "Trulic.Runtime.Internal.TrulicAliasDefaultAttribute";
    private const int DefaultKindInvalid = 1;
    private const int DefaultKindUnknown = 2;

    private static readonly DiagnosticDescriptor InvalidDefaultRule = new(
        id: InvalidDefaultDiagnosticId,
        title: "A constrained Trulic alias default fails its checks",
        messageFormat:
            "'{0}' is a constrained Trulic alias whose default value fails its checks. "
            + "Use '{0}.Create(...)' or '{0}.Parse(...)' instead.",
        category: "Trulic",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "Creating a constrained Trulic alias with default or parameterless new bypasses its checks and fails on use.",
        helpLinkUri: "https://github.com/trulic/trulic/issues/1560");

    private static readonly DiagnosticDescriptor UnknownDefaultRule = new(
        id: UnknownDefaultDiagnosticId,
        title: "A constrained Trulic alias default could not be proven valid",
        messageFormat:
            "'{0}' is a constrained Trulic alias whose default value could not be proven valid at compile time. "
            + "Use '{0}.Create(...)' or '{0}.Parse(...)' instead.",
        category: "Trulic",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description:
            "The default value of this constrained Trulic alias is checked at runtime on use and may throw.",
        helpLinkUri: "https://github.com/trulic/trulic/issues/1560");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [InvalidDefaultRule, UnknownDefaultRule];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var defaultAttr = GeneratedCallSite.FindRuntimeAssembly(context.Compilation)
            ?.GetTypeByMetadataName(AliasDefaultAttributeName);
        if (defaultAttr is null)
            return;

        context.RegisterOperationAction(
            operationContext => AnalyzeDefaultValue(operationContext, defaultAttr),
            OperationKind.DefaultValue);
        context.RegisterOperationAction(
            operationContext => AnalyzeObjectCreation(operationContext, defaultAttr),
            OperationKind.ObjectCreation);
    }

    private static void AnalyzeDefaultValue(OperationAnalysisContext context, INamedTypeSymbol defaultAttr)
    {
        var operation = (IDefaultValueOperation)context.Operation;
        if (operation.IsImplicit)
            return;
        ReportIfUnsafeDefault(context, operation.Type, operation.Syntax.GetLocation(), defaultAttr);
    }

    private static void AnalyzeObjectCreation(OperationAnalysisContext context, INamedTypeSymbol defaultAttr)
    {
        var operation = (IObjectCreationOperation)context.Operation;
        if (operation.IsImplicit || !operation.Arguments.IsEmpty)
            return;
        if (operation.Initializer is { } initializer && InitializerAssignsValue(initializer))
            return;
        ReportIfUnsafeDefault(context, operation.Type, operation.Syntax.GetLocation(), defaultAttr);
    }

    private static bool InitializerAssignsValue(IObjectOrCollectionInitializerOperation initializer)
    {
        foreach (var item in initializer.Initializers)
        {
            if (item is ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.Name: "Value" } })
                return true;
        }
        return false;
    }

    private static void ReportIfUnsafeDefault(
        OperationAnalysisContext context,
        ITypeSymbol? type,
        Location location,
        INamedTypeSymbol defaultAttr)
    {
        if (type is not INamedTypeSymbol namedType || !namedType.IsValueType)
            return;

        foreach (var attribute in namedType.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, defaultAttr))
                continue;
            if (attribute.ConstructorArguments.Length != 1 || attribute.ConstructorArguments[0].Value is not int kind)
                return;

            if (kind == DefaultKindInvalid)
            {
                context.ReportDiagnostic(Diagnostic.Create(InvalidDefaultRule, location, namedType.Name));
            }
            else if (kind == DefaultKindUnknown)
            {
                context.ReportDiagnostic(Diagnostic.Create(UnknownDefaultRule, location, namedType.Name));
            }
            return;
        }
    }
}
