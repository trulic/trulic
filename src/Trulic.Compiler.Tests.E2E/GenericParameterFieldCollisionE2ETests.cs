using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Tests.E2E.InvariantSweep;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The desired #709 behavior. A public field keeps its source name when that
/// name also names a declaration type parameter. The emitted type parameter
/// moves consistently through direct and nested uses.
/// <para>
/// Source cannot express a name with the reserved <c>__</c> prefix used by the
/// existing transition substitution. This grid therefore cannot spell a
/// source parameter that claims that replacement. Its expressible collision
/// sub-cube instead includes two simultaneous claims and asserts that all
/// emitted parameter names are distinct and disjoint from every public field.
/// </para>
/// <para>
/// Fixtures contain no examples or transitions. Those generic declaration
/// surfaces remain owned by #700.
/// </para>
/// </summary>
public class GenericParameterFieldCollisionE2ETests
{
    private static readonly string[] Scenarios = ["direct", "nested", "multiple"];

    private static IReadOnlyList<DeclarationKind> Hosts => SweepAxes.DeclarationKinds
        .Where(kind => kind.AstType == typeof(ShapeDecl) || kind.AstType == typeof(EntityDecl))
        .ToList();

    public static TheoryData<string, string, bool> Cells()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var host in Hosts)
        foreach (var scenario in Scenarios)
        foreach (var collides in new[] { false, true })
            data.Add(host.Name, scenario, collides);
        return data;
    }

    [Fact]
    public void Axes_BoundTheCompleteSourceExpressiblePopulation()
    {
        Assert.Equal(["shape", "entity"], Hosts.Select(host => host.Name));
        Assert.Equal(["direct", "nested", "multiple"], Scenarios);
        Assert.Equal(12, Cells().Count);

        var reserved = Lexer.Tokenize("__T");
        Assert.Contains(reserved.Diagnostics,
            diagnostic => diagnostic.Message.Contains("double underscore", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public void FieldContractAndGenericSubstitution_CompileAndExecute(
        string host, string scenario, bool collides)
    {
        var assembly = Compile(Source(host, scenario, collides));
        var expected = Expected(host, scenario, collides);
        var openType = assembly.GetType($"Test.TypeParamField.{expected.TypeName}`{expected.TypeArguments.Length}");
        Assert.NotNull(openType);

        var genericParameterNames = openType!.GetGenericArguments().Select(argument => argument.Name).ToList();
        Assert.Equal(expected.TypeArguments.Length, genericParameterNames.Count);
        Assert.Equal(genericParameterNames.Count, genericParameterNames.Distinct(StringComparer.Ordinal).Count());

        var closedType = openType.MakeGenericType(expected.TypeArguments);
        var properties = closedType.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .OrderBy(property => property.MetadataToken)
            .ToList();
        Assert.Equal(expected.Fields.Select(field => field.Name), properties.Select(property => property.Name));
        Assert.Empty(genericParameterNames.Intersect(properties.Select(property => property.Name), StringComparer.Ordinal));

        var constructor = Assert.Single(closedType.GetConstructors());
        var instance = constructor.Invoke(expected.Fields.Select(field => field.Value).ToArray());
        Assert.NotNull(instance);
        foreach (var (name, type, value) in expected.Fields)
        {
            var property = Assert.Single(properties, candidate => candidate.Name == name);
            Assert.Equal(type, property.PropertyType);
            Assert.Equal(value, property.GetValue(instance));
        }
    }

    private static string Source(string host, string scenario, bool collides)
    {
        var fields = (scenario, collides) switch
        {
            ("direct", true) => "T: T",
            ("direct", false) => "Value: T",
            ("nested", true) => "T: List<T>\n  Other: U",
            ("nested", false) => "Items: List<T>\n  Other: U",
            ("multiple", true) => "T: T\n  U: U",
            ("multiple", false) => "First: T\n  Second: U",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
        };
        var typeParams = scenario == "direct" ? "T" : "T, U";
        var identity = host == "entity" ? "  Id: String\n" : "";
        return $"module Test.TypeParamField\n\n{host} Carrier<{typeParams}> {{\n{identity}  {fields}\n}}";
    }

    private static ExpectedCell Expected(string host, string scenario, bool collides)
    {
        var fields = (scenario, collides) switch
        {
            ("direct", true) => new[] { new ExpectedField("T", typeof(long), 41L) },
            ("direct", false) => new[] { new ExpectedField("Value", typeof(long), 41L) },
            ("nested", true) =>
            [
                new ExpectedField("T", typeof(Trulic.Runtime.TrulicList<long>),
                    Trulic.Runtime.TrulicList.Of(2L, 3L)),
                new ExpectedField("Other", typeof(string), "nested"),
            ],
            ("nested", false) =>
            [
                new ExpectedField("Items", typeof(Trulic.Runtime.TrulicList<long>),
                    Trulic.Runtime.TrulicList.Of(2L, 3L)),
                new ExpectedField("Other", typeof(string), "nested"),
            ],
            ("multiple", true) =>
            [
                new ExpectedField("T", typeof(long), 43L),
                new ExpectedField("U", typeof(string), "multiple"),
            ],
            ("multiple", false) =>
            [
                new ExpectedField("First", typeof(long), 43L),
                new ExpectedField("Second", typeof(string), "multiple"),
            ],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
        };
        if (host == "entity")
            fields = [new ExpectedField("Id", typeof(string), "entity-1"), .. fields];

        return new ExpectedCell("Carrier", scenario == "direct" ? [typeof(long)] : [typeof(long), typeof(string)], fields);
    }

    private static Assembly Compile(string source)
    {
        var module = TrulicParser.Parse(source);
        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Fixture failed analysis:\n" + string.Join("\n", errors.Select(error => $"{error.Code}: {error.Message}")));

        var emitted = CodeGenPipeline.EmitProject([module], ["Cell.trulic"], config: null).ToList();
        var compilation = CSharpCompilation.Create(
            "TypeParamField_" + Guid.NewGuid().ToString("N"),
            emitted.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)),
            RoslynReferences.Shared,
            RoslynReferences.NrtStrictOptions);
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted,
            "The #709 cell must compile after generic-parameter substitution");
        peStream.Position = 0;
        return Assembly.Load(peStream.ToArray());
    }

    private sealed record ExpectedCell(
        string TypeName,
        Type[] TypeArguments,
        ExpectedField[] Fields);

    private sealed record ExpectedField(string Name, Type Type, object Value);
}
