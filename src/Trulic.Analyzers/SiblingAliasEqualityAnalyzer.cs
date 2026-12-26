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
            + "Compare two values of one alias, or cast the sides to '{3}' and '{4}' to compare the base values.",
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
            operationContext =>
            {
                var (kind, left, right) = operationContext.Operation switch
                {
                    IBinaryOperation binary => (binary.OperatorKind, binary.LeftOperand, binary.RightOperand),
                    ITupleBinaryOperation tuples => (tuples.OperatorKind, tuples.LeftOperand, tuples.RightOperand),
                    _ => default,
                };
                if (kind is BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals)
                    Compare(operationContext, kind, Written(left), Written(right), aliasAttribute, new(StringComparer.Ordinal));
            },
            OperationKind.Binary, OperationKind.TupleBinary);
    }

    private static void Compare(
        OperationAnalysisContext context, BinaryOperatorKind kind, Side left, Side right, INamedTypeSymbol aliasAttribute,
        HashSet<string> reported)
    {
        // Tuples compare element by element.
        if (Elements(left) is { } lefts && Elements(right) is { } rights)
        {
            for (var i = 0; i < Math.Min(lefts.Count, rights.Count); i++)
                Compare(context, kind, lefts[i], rights[i], aliasAttribute, reported);
            return;
        }
        if (AliasOf(left.Type, aliasAttribute) is not { } leftAlias
            || AliasOf(right.Type, aliasAttribute) is not { } rightAlias
            || Widens(leftAlias, rightAlias, aliasAttribute)
            || Widens(rightAlias, leftAlias, aliasAttribute)
            || !reported.Add(string.Join(" ", new[] { leftAlias.ToDisplayString(), rightAlias.ToDisplayString() }.OrderBy(name => name, StringComparer.Ordinal))))
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            Rule,
            context.Operation.Syntax.GetLocation(),
            leftAlias.Name,
            rightAlias.Name,
            kind is BinaryOperatorKind.Equals ? "==" : "!=",
            BaseCast(left.Type, leftAlias, aliasAttribute),
            BaseCast(right.Type, rightAlias, aliasAttribute)));
    }

    /// <summary>The elements of a tuple literal, or of the type of another tuple. A literal such as <c>(user, null)</c> has
    /// no type of its own.</summary>
    private static IReadOnlyList<Side>? Elements(Side side) =>
        side.Literal is { } literal ? [.. literal.Elements.Select(Written)]
        : Unwrapped(side.Type) is INamedTypeSymbol { IsTupleType: true, TupleElements: var elements }
            ? [.. elements.Select(element => new Side(null, element.Type))]
            : null;

    /// <summary>The operand before C# converts it. An explicit cast or <c>.Value</c> states the base comparison, so it is
    /// not looked through.</summary>
    private static Side Written(IOperation operand)
    {
        while (operand is IConversionOperation { IsImplicit: true } conversion)
            operand = conversion.Operand;
        return new Side(operand as ITupleOperation, operand.Type);
    }

    private readonly struct Side(ITupleOperation? literal, ITypeSymbol? type)
    {
        public ITupleOperation? Literal { get; } = literal;

        public ITypeSymbol? Type { get; } = type;
    }

    private static ITypeSymbol? Unwrapped(ITypeSymbol? type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    /// <summary>The type below every alias of <paramref name="alias"/>, nullable where the operand is.</summary>
    private static string BaseCast(ITypeSymbol? operand, INamedTypeSymbol alias, INamedTypeSymbol aliasAttribute)
    {
        ITypeSymbol? held = alias;
        while (AliasOf(held, aliasAttribute) is { } step)
            held = HeldBy(step);
        var spelled = (held ?? alias).ToDisplayString(NullableFlowState.NotNull, SymbolDisplayFormat.MinimallyQualifiedFormat);
        return held is { IsValueType: true } && !SymbolEqualityComparer.Default.Equals(operand, alias)
            ? spelled + "?"
            : spelled;
    }

    private static INamedTypeSymbol? AliasOf(ITypeSymbol? type, INamedTypeSymbol aliasAttribute)
    {
        if (Unwrapped(type) is not INamedTypeSymbol { IsValueType: true } named)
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

    private static INamedTypeSymbol? BaseAliasOf(INamedTypeSymbol alias, INamedTypeSymbol aliasAttribute) =>
        AliasOf(HeldBy(alias), aliasAttribute);

    private static ITypeSymbol? HeldBy(INamedTypeSymbol alias)
    {
        foreach (var member in alias.GetMembers("Value"))
            if (member is IPropertySymbol { Type: var held })
                return held;
        return null;
    }
}
