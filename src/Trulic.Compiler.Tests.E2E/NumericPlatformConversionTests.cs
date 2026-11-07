using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Trulic.Compiler.Tests.E2E;

public class NumericPlatformConversionTests
{
    [Fact]
    public void UpgradeGate_CoversEveryNativeTestProject()
    {
        var root = GoldenFile.RepoRoot();
        var projects = Directory.GetFiles(Path.Combine(root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Where(path => Path.GetFileNameWithoutExtension(path).EndsWith(".Tests", StringComparison.Ordinal)
                || System.Xml.Linq.XDocument.Load(path).Descendants("IsTestProject").Any(e => e.Value == "true"))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/')).Order().ToArray();
        Assert.Equal(7, projects.Length);
        var text = File.ReadAllText(Path.Combine(root, "docs/testing/numeric-runtime-upgrade.md"));
        var documented = System.Text.RegularExpressions.Regex.Matches(text, "'([^']+\\.csproj)'")
            .Select(match => match.Groups[1].Value).Order().ToArray();
        Assert.Equal(projects, documented);
    }

    public static IEnumerable<object[]> Programs() => EmittedProgramCorpus.Names().Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(Programs))]
    public void EmittedPrograms_DoNotDependOnPlatformFloatingConversion(string name)
    {
        Assert.Empty(PlatformFloatingConversions.Find(EmittedProgramCorpus.Compile(name)));
    }

    [Theory]
    [InlineData("(decimal)0.1d", "decimal", "double input")]
    [InlineData("(double)input", "double", "decimal input")]
    [InlineData("(double)input", "double", "System.Numerics.BigInteger input")]
    [InlineData("new decimal(input)", "decimal", "double input")]
    [InlineData("System.Convert.ToDecimal(input)", "decimal", "double input")]
    [InlineData("System.Convert.ToDecimal(input)", "decimal", "object input")]
    [InlineData("input.ToDecimal(null)", "decimal", "System.IConvertible input")]
    [InlineData("double.CreateChecked(input)", "double", "System.Numerics.BigInteger input")]
    [InlineData("System.Numerics.BigInteger.CreateChecked(input)", "System.Numerics.BigInteger", "double input")]
    [InlineData("input.GetDecimal()", "decimal", "System.Text.Json.JsonElement input")]
    public void TheGate_DetectsEachAffectedRouteIncludingAConstantCast(string expression, string result, string parameter)
    {
        var compilation = Compile($"public static class Probe {{ public static {result} Convert({parameter}) => {expression}; }}");
        Assert.Single(PlatformFloatingConversions.Find(compilation));
    }

    [Fact]
    public void ExactDecimalAndIntegerConstruction_RemainsAvailable()
    {
        var compilation = Compile("public static class Probe { public static decimal Value() => new decimal(1, 0, 0, false, 1); public static System.Numerics.BigInteger Whole() => new System.Numerics.BigInteger(123L); }");
        Assert.Empty(PlatformFloatingConversions.Find(compilation));
    }

    private static CSharpCompilation Compile(string source)
    {
        var compilation = CSharpCompilation.Create("PlatformConversions", [CSharpSyntaxTree.ParseText(source)],
            RoslynReferences.Shared, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        return compilation;
    }
}

internal static class PlatformFloatingConversions
{
    public static IReadOnlyList<string> Find(CSharpCompilation compilation)
    {
        var found = new List<string>();
        foreach (var tree in compilation.SyntaxTrees.Where(tree => !tree.FilePath.StartsWith(HostInference.HostImplementationPrefix, StringComparison.Ordinal)))
        {
            var model = compilation.GetSemanticModel(tree);
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                var affected = node switch
                {
                    CastExpressionSyntax cast => Pair(model.GetTypeInfo(cast.Expression).Type, model.GetTypeInfo(cast.Type).Type),
                    BaseObjectCreationExpressionSyntax creation when model.GetSymbolInfo(creation).Symbol is IMethodSymbol constructor =>
                        creation.ArgumentList?.Arguments.Any(argument => Pair(model.GetTypeInfo(argument.Expression).Type, constructor.ContainingType)) == true,
                    InvocationExpressionSyntax call when model.GetSymbolInfo(call).Symbol is IMethodSymbol method =>
                        AffectedCall(call, method, model),
                    _ => false,
                };
                if (affected) found.Add(tree.FilePath + ": " + node);
            }
        }
        return found;
    }

    private static bool AffectedCall(InvocationExpressionSyntax call, IMethodSymbol method, SemanticModel model)
    {
        var owner = method.ContainingType.ToDisplayString();
        if ((owner is "System.Text.Json.JsonElement" or "System.Text.Json.Utf8JsonReader")
            && method.Name is "GetDecimal" or "GetDouble" or "GetSingle") return true;
        if (owner == "System.IConvertible" && method.Name is "ToDecimal" or "ToDouble" or "ToSingle") return true;
        if (owner == "System.Convert" && (method.Name == "ChangeType"
            || method.Name is "ToDecimal" or "ToDouble" or "ToSingle"
                && call.ArgumentList.Arguments.Any(argument => model.GetTypeInfo(argument.Expression).Type?.SpecialType == SpecialType.System_Object))) return true;
        return call.ArgumentList.Arguments.Any(argument => Pair(model.GetTypeInfo(argument.Expression).Type, method.ReturnType));
    }

    private static bool Pair(ITypeSymbol? source, ITypeSymbol? target) =>
        Binary(source) && Exact(target) || Exact(source) && Binary(target);

    private static bool Binary(ITypeSymbol? type) => type?.SpecialType is SpecialType.System_Double or SpecialType.System_Single;
    private static bool Exact(ITypeSymbol? type) => type?.SpecialType == SpecialType.System_Decimal
        || type?.ToDisplayString() == "System.Numerics.BigInteger";
}
