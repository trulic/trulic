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
/// The scenario axis is hand-kept around the #709 mechanism. A new generated
/// declaration scope or a new type-position consumer must add a scenario or an
/// explicit omission here.
/// </para>
/// <para>
/// Each fixture constructs the host with explicit type arguments in a verify
/// row and executes that row after compilation. Generic examples, inferred or
/// unspelled constructor arguments, and generic transition entry calls remain
/// owned by #700; this class uses none of those forms.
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
    public void Axes_BoundTheCoveredSourceExpressibleSubcube()
    {
        Assert.Equal(["shape", "entity"], Hosts.Select(host => host.Name));
        Assert.Equal(["direct", "nested", "multiple"], Scenarios);
        Assert.Equal(12, Cells().Count);

        var reserved = Lexer.Tokenize("__T");
        Assert.Contains(reserved.Diagnostics,
            diagnostic => diagnostic.Message.Contains("double underscore", StringComparison.Ordinal));

        var one = Assert.IsType<ConstructExpr>(
            TrulicParser.ParseExpression("Carrier<Integer> { Value: 1 }"));
        Assert.Equal("Carrier", one.Type.Name);
        Assert.Equal(["Integer"], one.Type.TypeArgs.Select(argument => argument.Name));
        var two = Assert.IsType<ConstructExpr>(
            TrulicParser.ParseExpression("Carrier<Integer, String> { First: 1, Second: \"x\" }"));
        Assert.Equal("Carrier", two.Type.Name);
        Assert.Equal(["Integer", "String"], two.Type.TypeArgs.Select(argument => argument.Name));
    }

    [Fact]
    public void GeneratedParserMember_AlsoClaimsTheDeclarationScope()
    {
        var assembly = Compile("""
            module Test.TypeParamField

            shape Carrier<Parse> {
              Value: Parse
            }

            pure ExplicitClosedConstruction(): Boolean
              verify "explicit closed construction" { () == true }
            {
              let carrier = Carrier<Integer> { Value: 17 };
              return carrier.Value == 17;
            }
            """);

        var openType = assembly.GetType("Test.TypeParamField.Carrier`1");
        Assert.NotNull(openType);
        Assert.NotEqual("Parse", Assert.Single(openType!.GetGenericArguments()).Name);
        Assert.NotNull(openType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static));
    }

    [Fact]
    public void EveryExpressibleGeneratedMember_ClaimsTheDeclarationScope()
    {
        var baseline = Compile(GeneratedMemberSource("Safe"));
        var baselineType = baseline.GetType("Test.TypeParamField.Carrier`1");
        Assert.NotNull(baselineType);

        var generatedNames = baselineType!
            .GetMembers(BindingFlags.Public | BindingFlags.NonPublic
                | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(member => member.Name)
            .Where(name => name != "Value")
            .Where(IsSourceTypeIdentifier)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(
            ["Deconstruct", "EqualityContract", "Equals",
             "GetHashCode", "Parse", "ParseAt", "ParseDraft", "PrintMembers", "ToString", "Validate"],
            generatedNames);

        foreach (var generatedName in generatedNames)
        {
            var assembly = Compile(GeneratedMemberSource(generatedName));
            var openType = assembly.GetType("Test.TypeParamField.Carrier`1");
            Assert.NotNull(openType);
            Assert.NotEqual(generatedName, Assert.Single(openType!.GetGenericArguments()).Name);
        }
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

        AssertBoundaryParser(closedType, host, scenario, collides);

        var rows = EmittedManifest.EntriesIn(assembly);
        var row = Assert.Single(rows);
        var context = new RecordingRunContext();
        row.Run(context);
        Assert.Equal(VerifyOutcome.Pass, context.Outcome);
    }

    private static void AssertBoundaryParser(
        Type closedType, string host, string scenario, bool collides)
    {
        var input = new Dictionary<string, object?>();
        if (host == "entity") input["Id"] = "boundary-entity";
        switch (scenario, collides)
        {
            case ("direct", true): input["T"] = 71L; break;
            case ("direct", false): input["Value"] = 71L; break;
            case ("nested", true):
                input["T"] = new object?[] { 7L, 9L };
                input["Other"] = "boundary";
                break;
            case ("nested", false):
                input["Items"] = new object?[] { 7L, 9L };
                input["Other"] = "boundary";
                break;
            case ("multiple", true):
                input["T"] = 73L;
                input["U"] = "boundary";
                break;
            case ("multiple", false):
                input["First"] = 73L;
                input["Second"] = "boundary";
                break;
        }

        Func<object?, string, bool, Trulic.Runtime.ParseResult<long>> parseInteger =
            (raw, _, _) => Trulic.Runtime.ParseResult.Success((long)raw!);
        Func<object?, string, bool, Trulic.Runtime.ParseResult<string>> parseString =
            (raw, _, _) => Trulic.Runtime.ParseResult.Success((string)raw!);
        var arguments = scenario == "direct"
            ? new object?[] { input, parseInteger }
            : [input, parseInteger, parseString];
        var parse = Assert.Single(closedType.GetMethods(BindingFlags.Public | BindingFlags.Static),
            method => method.Name == "Parse");
        var result = parse.Invoke(null, arguments)!;
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        var value = result.GetType().GetProperty("Value")!.GetValue(result)!;
        foreach (var (name, expected) in input)
        {
            var actual = closedType.GetProperty(name)!.GetValue(value);
            if (expected is object?[] elements)
                Assert.Equal(elements.Cast<long>(), ((IEnumerable<long>)actual!));
            else
                Assert.Equal(expected, actual);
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
        return $"module Test.TypeParamField\n\n{host} Carrier<{typeParams}> {{\n{identity}  {fields}\n}}\n\n"
            + VerificationSource(host, scenario, collides);
    }

    private static bool IsSourceTypeIdentifier(string name)
    {
        var tokens = Lexer.Tokenize(name);
        return tokens.Diagnostics.Count == 0
            && tokens.Tokens.Count >= 2
            && tokens.Tokens[0].Kind == TokenKind.TypeIdentifier
            && tokens.Tokens[1].Kind == TokenKind.Eof;
    }

    private static string GeneratedMemberSource(string typeParameter) => $$"""
        module Test.TypeParamField

        error CarrierError { Invalid }

        shape Carrier<{{typeParameter}}> {
          Value: {{typeParameter}}
          check Value == Value rejects CarrierError.Invalid
        }
        """;

    private static string VerificationSource(string host, string scenario, bool collides)
    {
        var type = scenario == "direct" ? "Carrier<Integer>" : "Carrier<Integer, String>";
        var id = host == "entity" ? "Id: \"verify-entity\", " : "";
        var assignments = (scenario, collides) switch
        {
            ("direct", true) => "T: 101",
            ("direct", false) => "Value: 101",
            ("nested", true) => "T: items, Other: \"verify-nested\"",
            ("nested", false) => "Items: items, Other: \"verify-nested\"",
            ("multiple", true) => "T: 103, U: \"verify-multiple\"",
            ("multiple", false) => "First: 103, Second: \"verify-multiple\"",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
        };
        var assertions = (scenario, collides) switch
        {
            ("direct", true) => "carrier.T == 101",
            ("direct", false) => "carrier.Value == 101",
            ("nested", true) =>
                "carrier.T == [5, 8] && carrier.Other == \"verify-nested\"",
            ("nested", false) =>
                "carrier.Items == [5, 8] && carrier.Other == \"verify-nested\"",
            ("multiple", true) =>
                "carrier.T == 103 && carrier.U == \"verify-multiple\"",
            ("multiple", false) =>
                "carrier.First == 103 && carrier.Second == \"verify-multiple\"",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
        };
        if (host == "entity")
            assertions = "carrier.Id == \"verify-entity\" && " + assertions;

        var parameters = scenario == "nested" ? "items: List<Integer>" : "";
        var arguments = scenario == "nested" ? "[5, 8]" : "";
        return $$"""
            pure ExplicitClosedConstruction({{parameters}}): Boolean
              verify "explicit closed construction" { ({{arguments}}) == true }
            {
              let carrier = {{type}} { {{id}}{{assignments}} };
              return {{assertions}};
            }
            """;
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
        var roslynErrors = CompilationCache.Diagnostics(compilation)
            .Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(roslynErrors.Count == 0,
            "The #709 cell must compile after generic-parameter substitution:\n"
            + string.Join("\n", roslynErrors.Select(error => $"{error.Id}: {error.GetMessage()}")));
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
