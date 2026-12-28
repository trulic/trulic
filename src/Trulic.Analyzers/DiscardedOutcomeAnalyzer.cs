using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Trulic.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class DiscardedOutcomeAnalyzer : DiagnosticAnalyzer
{
    public const string DiagnosticId = "TRULICA002";

    private static readonly DiagnosticDescriptor Rule = new(
        DiagnosticId, "A host discards a Trulic outcome",
        "Call '{0}' implicitly discards {1}. Use the value or write '_ = ...' to discard it explicitly.",
        "Trulic", DiagnosticSeverity.Warning, isEnabledByDefault: true,
        helpLinkUri: "https://github.com/trulic/trulic/issues/1426");

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(start =>
        {
            var runtime = GeneratedCallSite.FindRuntimeAssembly(start.Compilation);
            if (runtime is null) return;
            var result = runtime.GetTypeByMetadataName("Trulic.Runtime.Result`2");
            var outcome = runtime.GetTypeByMetadataName("Trulic.Runtime.DomainOutcome`1");
            var parse = runtime.GetTypeByMetadataName("Trulic.Runtime.ParseResult`1");
            var option = runtime.GetTypeByMetadataName("Trulic.Runtime.Option`1");
            var task = start.Compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
            var report = start.Compilation.SourceModule.ReferencedAssemblySymbols
                .FirstOrDefault(assembly => assembly.Name == "Trulic.HostTesting")?.GetTypeByMetadataName("Trulic.HostTesting.HostReport");
            var validator = runtime.GetTypeByMetadataName("Trulic.Runtime.Internal.TrulicAliasValidatorAttribute");

            start.RegisterOperationAction(context =>
            {
                var statement = (IExpressionStatementOperation)context.Operation;
                var value = statement.Operation;
                while (value is IConditionalAccessOperation access)
                    value = access.WhenNotNull;
                if (value is not IInvocationOperation call) return;
                var type = call.Type as INamedTypeSymbol;
                string? loss = null;
                if (Is(type, result))
                    loss = Is(type!.TypeArguments[0] as INamedTypeSymbol, outcome)
                        ? "the successful value and any intents for the host, or the rejection"
                        : "the successful value or the rejection";
                else if (Is(type, outcome)) loss = "the value and any intents for the host";
                else if (Is(type, parse)) loss = "the parsed value or the collected parse errors";
                else if (Is(type, option)) loss = "the value or its absence";
                else if (Is(type, task) && Is(type!.TypeArguments[0] as INamedTypeSymbol, report))
                    loss = "the task of a host check, so a difference cannot fail the test";
                else if (call.Type?.SpecialType == SpecialType.System_Boolean
                    && validator is not null
                    && call.TargetMethod.GetAttributes().Any(attribute =>
                        SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, validator)))
                    loss = "the Boolean decision about whether the value satisfies the alias checks";
                if (loss is null) return;

                context.ReportDiagnostic(Diagnostic.Create(Rule, call.Syntax.GetLocation(),
                    call.TargetMethod.ContainingType.Name + "." + call.TargetMethod.Name, loss));
            }, OperationKind.ExpressionStatement);
        });
    }

    private static bool Is(INamedTypeSymbol? type, INamedTypeSymbol? definition)
        => type is not null && definition is not null
            && SymbolEqualityComparer.Default.Equals(type.OriginalDefinition, definition);
}
