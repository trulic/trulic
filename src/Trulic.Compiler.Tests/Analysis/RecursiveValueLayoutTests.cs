using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.Analysis;

public class RecursiveValueLayoutTests
{
    private const string RecursiveValueLayout = DiagnosticCodes.RecursiveValueLayout;

    [Theory]
    [InlineData("type A: Option<A>")]
    [InlineData("type A: Option<B>\ntype B: Option<A>")]
    public void RecursiveOptionAliases_ReachTheLayoutDiagnosticWhenAMatchReadsTheirDomain(
        string aliases)
    {
        var diagnostics = Diagnostics($$"""
            module Probe.MatchLayout

            {{aliases}}

            pure Read(value: A): Integer {
              return match value {
                _ => 0
              };
            }
            """);

        Assert.Contains(diagnostics, diagnostic => diagnostic.Item2 == RecursiveValueLayout);
    }

    [Fact]
    public void AliasStoredInsideOption_IsRefusedAtTheAlias()
    {
        var diagnostics = Diagnostics("""
            module Probe.Layout

            type A: Option<A>
            """);

        Assert.Equal(
            [("Probe.Layout", RecursiveValueLayout, DiagnosticSeverity.Error, 3, 1,
                "Type alias 'A' has a recursive value layout: A → Option<A> → A. " +
                "A value type cannot contain itself through inline storage. Add a List or Map " +
                "boundary, or change the recursive type.")],
            diagnostics);
    }

    [Fact]
    public void MutualInlineCycle_IsRefusedAtEachAlias()
    {
        var diagnostics = Diagnostics("""
            module Probe.Layout

            type A: Option<B>
            type B: Result<Integer, A>
            """);

        Assert.Equal(
            [
                Expected("Probe.Layout", 3, "A", "A → Option<B> → B → Result<Integer, A> → A"),
                Expected("Probe.Layout", 4, "B", "B → Result<Integer, A> → A → Option<B> → B"),
            ],
            diagnostics);
    }

    [Fact]
    public void NestedInlineContainers_AreWalkedToTheAlias()
    {
        var diagnostics = Diagnostics("""
            module Probe.Layout

            type A: Option<Result<Integer, Option<A>>>
            """);

        Assert.Equal(
            [Expected("Probe.Layout", 3, "A",
                "A → Option<Result<Integer, Option<A>>> → Result<Integer, Option<A>> → Option<A> → A")],
            diagnostics);
    }

    [Theory]
    [InlineData("Result<A, Integer>")]
    [InlineData("Result<Integer, A>")]
    public void ResultStoresBothChannelsInline(string baseType)
    {
        var diagnostics = Diagnostics($$"""
            module Probe.ResultChannel

            type A: {{baseType}}
            """);

        Assert.Equal(
            [Expected("Probe.ResultChannel", 3, "A", $"A → {baseType} → A")],
            diagnostics);
    }

    [Fact]
    public void ForeignInlineCycle_IsResolvedByDeclarationIdentity()
    {
        var diagnostics = Diagnostics(
            """
            module Alpha

            import Beta

            type A: Option<B>
            """,
            """
            module Beta

            import Alpha

            type B: Result<Integer, A>
            """);

        Assert.Equal(
            [
                Other("Alpha", DiagnosticCodes.ImportCycle, 3),
                Expected("Alpha", 5, "A", "A → Option<B> → B → Result<Integer, A> → A"),
                Other("Beta", DiagnosticCodes.ImportCycle, 3),
                Expected("Beta", 5, "B", "B → Result<Integer, A> → A → Option<B> → B"),
            ],
            diagnostics);
    }

    [Fact]
    public void EveryBuiltInContainer_IsClassifiedByItsActualStorage()
    {
        var runtimeTypes = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["List"] = typeof(TrulicList<>),
            ["Map"] = typeof(TrulicMap<,>),
            ["Option"] = typeof(Option<>),
            ["Result"] = typeof(Result<,>),
        };
        Assert.Equal(SymbolTable.BuiltInGenericArities.Count, runtimeTypes.Count);

        foreach (var (container, arity) in SymbolTable.BuiltInGenericArities)
        {
            var storesInline = StoresGenericArgumentInline(runtimeTypes[container]);
            Assert.Equal(
                storesInline,
                RecursiveValueLayoutAnalyzer.StoresTypeArgumentsInline(container));
            var type = (container, arity) switch
            {
                ("List" or "Option", 1) => $"{container}<A>",
                ("Map", 2) => "Map<Integer, A>",
                ("Result", 2) => "Result<Integer, A>",
                _ => throw new InvalidOperationException(
                    $"Classify the storage of built-in container {container}/{arity}."),
            };
            var module = $"Probe.Container{container}";
            var diagnostics = Diagnostics($$"""
                module {{module}}

                type A: {{type}}
                """);

            Assert.Equal(storesInline ? 1 : 0, diagnostics.Count);
            if (storesInline)
            {
                Assert.Equal(
                    Expected(module, 3, "A", $"A → {type} → A"),
                    diagnostics[0]);
            }
        }
    }

    private static bool StoresGenericArgumentInline(Type genericType) =>
        genericType.GetFields(
                System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.NonPublic)
            .Any(field => ContainsInlineGenericParameter(field.FieldType));

    private static bool ContainsInlineGenericParameter(Type type)
    {
        if (type.IsGenericParameter) return true;
        return type.IsValueType
            && type.IsGenericType
            && type.GetGenericArguments().Any(ContainsInlineGenericParameter);
    }

    [Fact]
    public void ReferenceBackedBoundary_EndsAnOtherwiseInlinePath()
    {
        Assert.Empty(Diagnostics("""
            module Probe.Boundary

            type A: Option<Result<Integer, List<A>>>
            type B: Result<Map<Integer, B>, Integer>
            """));
    }

    [Fact]
    public void AliasLeadingIntoARecursiveLayout_IsNotReported()
    {
        var diagnostics = Diagnostics("""
            module Probe.Layout

            type C: Option<A>
            type A: Option<A>
            """);

        Assert.Equal(
            [Expected("Probe.Layout", 4, "A", "A → Option<A> → A")],
            diagnostics);
    }

    [Fact]
    public void OrdinaryAliasCycle_RemainsOwnedByAliasCycleDiagnostic()
    {
        var diagnostics = AllDiagnostics("""
            module Probe.Cycle

            type A: B
            type B: A
            """);

        Assert.Equal(
            [
                (DiagnosticCodes.AliasCycle, 3, 1),
                (DiagnosticCodes.AliasCycle, 4, 1),
            ],
            diagnostics);
    }

    [Fact]
    public void TheCode_IsBand2NonOverridable() =>
        Assert.False(
            Trulic.Compiler.Config.ConfigSeverityPolicy.ConfigSeverityPolicyFunctions.IsOverridable(
                2, DiagnosticCodes.RecursiveValueLayout));

    private static (string? Module, string Code, DiagnosticSeverity Severity,
        int Line, int Column, string? Message) Expected(
            string module, int line, string alias, string path) =>
        (module, RecursiveValueLayout, DiagnosticSeverity.Error, line, 1,
            $"Type alias '{alias}' has a recursive value layout: {path}. " +
            "A value type cannot contain itself through inline storage. Add a List or Map " +
            "boundary, or change the recursive type.");

    private static (string? Module, string Code, DiagnosticSeverity Severity,
        int Line, int Column, string? Message) Other(string module, string code, int line) =>
        (module, code, DiagnosticSeverity.Error, line, 1, null);

    private static List<(string? Module, string Code, DiagnosticSeverity Severity,
        int Line, int Column, string? Message)> Diagnostics(params string[] sources) =>
        SemanticAnalyzer.Analyze(sources.Select(TrulicParser.Parse).ToList()).ModuleDiagnostics
            .Select(entry => (entry.ModuleName, entry.Diagnostic.Code, entry.Diagnostic.Severity,
                entry.Diagnostic.Location.Line, entry.Diagnostic.Location.Column,
                entry.Diagnostic.Code == RecursiveValueLayout ? entry.Diagnostic.Message : null))
            .OrderBy(entry => entry.ModuleName, StringComparer.Ordinal)
            .ThenBy(entry => entry.Line)
            .ToList();

    private static List<(string Code, int Line, int Column)> AllDiagnostics(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Select(diagnostic => (diagnostic.Code, diagnostic.Location.Line,
                diagnostic.Location.Column))
            .OrderBy(entry => entry.Line)
            .ThenBy(entry => entry.Column)
            .ThenBy(entry => entry.Code, StringComparer.Ordinal)
            .ToList();
}
