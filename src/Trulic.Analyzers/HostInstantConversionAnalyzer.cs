using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Trulic.Analyzers;

/// <summary>
/// Refuses an implicit <c>System.DateTime</c> → <c>System.DateTimeOffset</c>
/// conversion at a generated call site (#724, ADR "Host instants must carry their own offset").
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class HostInstantConversionAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "TRULICA001";

    private static readonly DiagnosticDescriptor Rule = new(
        id: DiagnosticId,
        title: "A host DateTime carries no offset",
        messageFormat:
            "'{0}' on generated '{1}' takes a 'System.DateTimeOffset'. The implicit conversion from "
            + "'System.DateTime' takes the offset from the machine's local time zone, so the instant "
            + "changes with the machine. Pass a 'System.DateTimeOffset'; for a UTC value write "
            + "'new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc))'.",
        category: "Trulic",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "A Trulic DateTime is a strict UTC point in time. The offset must come from the value, "
            + "never from the machine.",
        helpLinkUri: "https://github.com/trulic/trulic/issues/724");

    /// <summary>
    /// Names the owning member without its parameter list, so the message stays
    /// readable when a generated function carries capability parameters.
    /// </summary>
    private static readonly SymbolDisplayFormat OwnerFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        memberOptions: SymbolDisplayMemberOptions.IncludeContainingType);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var dateTime = context.Compilation.GetTypeByMetadataName("System.DateTime");
        var dateTimeOffset = context.Compilation.GetTypeByMetadataName("System.DateTimeOffset");
        if (dateTime is null || dateTimeOffset is null)
            return;

        context.RegisterOperationAction(
            operationContext => Analyze(operationContext, dateTime, dateTimeOffset),
            OperationKind.Conversion);
    }

    private static void Analyze(
        OperationAnalysisContext context,
        INamedTypeSymbol dateTime,
        INamedTypeSymbol dateTimeOffset)
    {
        var conversion = (IConversionOperation)context.Operation;

        // A cast the host wrote has syntax of its own, so this flag separates
        // the conversion the compiler inserted from the one a reader can see.
        if (!conversion.IsImplicit)
            return;

        if (!SymbolEqualityComparer.Default.Equals(conversion.Operand.Type, dateTime)
            || !SymbolEqualityComparer.Default.Equals(conversion.Type, dateTimeOffset))
        {
            return;
        }

        var receiver = GeneratedCallSite.ReceiverOf(conversion.Parent, dateTimeOffset);
        if (receiver is null || !GeneratedCallSite.IsGenerated(receiver))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            conversion.Syntax.GetLocation(),
            receiver.Name,
            (receiver.ContainingSymbol ?? receiver).ToDisplayString(OwnerFormat)));
    }
}
