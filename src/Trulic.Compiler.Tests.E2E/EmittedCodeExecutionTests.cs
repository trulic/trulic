using System.Numerics;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// Full-pipeline check: parses a Trulic module, runs semantic analysis,
/// emits C#, compiles it to an in-memory assembly, loads it, and invokes a
/// generated function via reflection — proving the emitted code is
/// behaviourally correct, not merely buildable.
/// </summary>
public class EmittedCodeExecutionTests
{
    [Fact]
    public void ForeignSpellingsRemainAvailableAsNames()
    {
        const string source = """
            module Test.Names
            shape Item { Count: Integer }
            pure Total(xs: List<Item>, null: Integer): Integer
            {
              let and = xs.map(x => x.Count).sum(x => x)
              let or = xs.Length
              return and + or + null

              verify "sum" { (xs: [Item { Count: 2 }], null: 3) == 6 }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        Assert.Equal(VerifyOutcome.Pass, Assert.Single(VerifyPredicateEmitGridTests.RunVerifyRows(source)).Outcome);
    }

    [Fact]
    public void DecisionsWithOneAndTwoInputs_ExecuteTheirRows()
    {
        const string source = """
            module Test.Tables
            pure One(a: Boolean): Integer
            {
              return match a {
                true => 1
                false => 2
              }

              verify "output" {
                (true) == 1
                (false) == 2
              }
            }
            pure Two(a: Boolean, b: Boolean): Integer
            {
              return match (a, b) {
                (true, false) => 3
                (_, _) => 4
              }

              verify "output" {
                (a: true, b: false) == 3
                (a: false, b: true) == 4
              }
            }
            """;

        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);
        Assert.Equal(4, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerifyOutcome.Pass, row.Outcome));
    }

    [Theory]
    [InlineData(EmitMode.Production)]
    [InlineData(EmitMode.Verification)]
    public void ScalarComparisons_CompileWhenTheHostTreatsWarningsAsErrors(EmitMode mode)
    {
        const string source = """
            module Test.Strict
            pure Same(n: Integer): Boolean {
              return n == n
              verify "same value" { (1) == true }
            }
            pure Large(flag: Boolean): Boolean {
              return (flag ? 1 : 2) == 2147483648
              verify "above Int32" { (true) == false }
            }
            pure Reversed(flag: Boolean): Boolean {
              return 2147483648 != (flag ? 1 : 2)
              verify "above Int32" { (false) == true }
            }
            pure Negated(flag: Boolean): Boolean {
              return -(flag ? 1 : 2) == 2147483648
              verify "negated choice" { (true) == false }
            }
            pure Below(flag: Boolean): Boolean {
              return (flag ? 1 : 2) < 2147483648
              verify "below the limit" { (false) == true }
            }
            pure Pick(n: Integer): Integer {
              if (1 == 2) { return 0 }
              return n
              verify "constant test" { (2) == 2 }
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        Assert.Empty(analysis.Diagnostics);
        var files = CodeGenPipeline.EmitProject(analysis.Modules, ["Strict.trulic"], null, mode);
        var compilation = RoslynReferences.CreateCompilation(
            files.Select(file => CSharpSyntaxTree.ParseText(file.SourceText, path: file.HintName)));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void ConstantMatches_KeepArmSelectionAndRejection()
    {
        const string source = """
            module Test.Dispatch
            enum Channel { Web, Store = 7 }
            type Via: Channel
            error Fault { Closed }

            pure Price(code: String, channel: Via, amount: Decimal): Integer
              rejects Fault
            {
              let fee = match code {
                "closed" => reject Fault.Closed
                "😀" => 5
                _ => 10
              }
              match channel {
                Web => { return fee }
                Store => { return fee + (match amount { 1.50 => 2, _ => 3 }) }
              }

              verify "channel prices" {
                ("closed", Channel.Web, 1.50) rejects Fault.Closed
                ("😀", Channel.Web, 1.50) == 5
                ("Closed", Channel.Store, 1.5) == 12
                ("😀", Channel.Store, 1.51) == 8
              }
            }

            pure Exact(d: Rational): Boolean {
              return match d {
                1.00000000000000000000000000001 => true
                _ => false
              }
              verify "no rounded match" {
                (1.0) == false
                (1.00000000000000000000000000001) == true
              }
            }

            pure Pick(n: Integer): Integer {
              return match n {
                -9223372036854775808 => 1
                0 => 2
                _ => n - 1
              }

              verify "only the selected arm runs" {
                (-9223372036854775808) == 1
                (0) == 2
                (4) == 3
              }
            }
            """;

        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);
        Assert.Equal(9, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerifyOutcome.Pass, row.Outcome));
    }

    [Fact]
    public void PipeDocumentationFixture_CompilesAndRunsEveryDeclaredRow()
    {
        var source = """
            module Probe.Pipes
            pure Formula(a: Boolean, b: Boolean): Boolean
            {
              return a || b

              verify "values" { (a: false, b: false) == false
                (a: true, b: false) == true }
            }
            pure Cases(a: Boolean, b: Boolean): Boolean
            { return match a || b { true => true
                false => false }

              verify "arms" { (a: false, b: false) == false
                (a: true, b: false) == true }
            }
            pure Literal(): String
            {
              return "a\\|b"

              verify "literal" { () == "a\\|b" }
            }

            type Gate: Boolean
              check value || value rejects InvalidGate("a|b")
              verify "gate" {
                (false) rejects InvalidGate
                (true) == true
              }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        var rows = VerifyPredicateEmitGridTests.RunVerifyRows(source);
        Assert.Equal(7, rows.Count);
        Assert.All(rows, row => Assert.Equal(VerifyOutcome.Pass, row.Outcome));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ElseIf_BothSpellingsExecuteEveryBranch(bool shortForm, bool hasFinalElse)
    {
        var body = "if (n < 0) { return 1 } else "
            + (shortForm ? "" : "{ ") + "if (n == 0) { return 2 }"
            + (hasFinalElse ? " else { return 3 }" : "")
            + (shortForm ? "" : " }") + (hasFinalElse ? "" : "\n return 3");
        var function = LoadFunction("module Test.Chain\npure Pick(n: Integer): Integer "
            + "{\n " + body + "\n verify \"signs\" { (-1) == 1\n (0) == 2\n (1) == 3 }\n}",
            "Test.Chain.ChainFunctions", "Pick");
        Assert.Equal(new object?[] { 1L, 2L, 3L }, new long[] { -1, 0, 1 }
            .Select(value => function.Invoke(null, [value])).ToArray());
    }

    [Theory]
    [InlineData("shape", "Decimal", "0.1234567890123456789012345678901")]
    [InlineData("entity", "Decimal", "0.1234567890123456789012345678901")]
    [InlineData("shape", "List<Decimal>", "[0.1234567890123456789012345678901]")]
    [InlineData("shape", "Option<Decimal>", "0.1234567890123456789012345678901")]
    public void DefaultJsonBoundary_RejectsInexactDecimal(string kind, string field, string json)
    {
        var assembly = LoadAssembly($"module Test.DefaultExact\n{kind} Input {{ Id: Integer, Amount: {field} }}");
        var type = assembly.GetType("Test.DefaultExact.Input")!;
        Assert.Throws<System.Text.Json.JsonException>(() =>
            System.Text.Json.JsonSerializer.Deserialize("{\"Amount\":" + json + "}", type));
    }

    [Theory]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(double))]
    [InlineData(typeof(float))]
    public void DefaultJsonBoundary_OpaqueTypeCannotBypassExactness(Type argument)
    {
        var assembly = LoadAssembly("module Test.DefaultGeneric\nshape Box<T> { Amount: T }");
        var type = assembly.GetType("Test.DefaultGeneric.Box`1")!.MakeGenericType(argument);
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(
            "{\"Amount\":0.1234567890123456789012345678901}", type));
        if (argument != typeof(decimal))
        {
            var value = Activator.CreateInstance(type, Convert.ChangeType(0.1, argument))!;
            Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Serialize(value, type));
        }
    }

    [Theory]
    [InlineData("shape", "Decimal", "1.25")]
    [InlineData("entity", "Decimal", "1.25")]
    [InlineData("shape", "List<Decimal>", "[1.25]")]
    [InlineData("shape", "Option<Decimal>", "1.25")]
    [InlineData("shape", "Map<String, Decimal>", "{\"a\":1.25}")]
    [InlineData("entity", "List<Option<Decimal>>", "[1.25]")]
    public void DefaultJsonBoundary_PreservesExactSuppliedDecimal(string kind, string field, string json)
    {
        var assembly = LoadAssembly($"module Test.DefaultRoundTrip\n{kind} Input {{ Id: Integer, Amount: {field} }}");
        var type = assembly.GetType("Test.DefaultRoundTrip.Input")!;
        var wire = "{\"Id\":1,\"Amount\":" + json + "}";
        var value = System.Text.Json.JsonSerializer.Deserialize(wire, type)!;
        Assert.Equal(wire, System.Text.Json.JsonSerializer.Serialize(value, type));
    }

    public static IEnumerable<object[]> OpaqueNumericKeyCells()
    {
        foreach (var root in SymbolTable.BuiltInTypeNames.Where(ConversionLattice.IsNumeric))
        foreach (var kind in new[] { "shape", "entity" })
        foreach (var route in new[] { "roundtrip", "json", "write" })
        foreach (var text in root switch
        {
            "Integer" => new[] { "0", "-1", "-9223372036854775808", "9223372036854775807" },
            "Decimal" => new[] { "0", "-1.25", "0.0000000000000000000000000001", "79228162514264337593543950335" },
            "Rational" => new[] { "0", "-1/3", "1/1000003", "100000000000000000000000000000000001/3" },
            _ => throw new InvalidOperationException(root),
        }) yield return new object[] { root, kind, route, text };
    }

    public static IEnumerable<object[]> OpaqueInvalidNumericKeys()
    {
        foreach (var root in SymbolTable.BuiltInTypeNames.Where(ConversionLattice.IsNumeric))
        foreach (var kind in new[] { "shape", "entity" })
        foreach (var text in root switch
        {
            "Integer" => new[] { "0.1", "9223372036854775808", "not-a-number" },
            "Decimal" => new[] { "0.1234567890123456789012345678901", "1/3", "79228162514264337593543950336" },
            "Rational" => new[] { "1e3", "3//2", "not-a-number" },
            _ => throw new InvalidOperationException(root),
        }) yield return new object[] { root, kind, text };
    }

    [Fact]
    public void OpaqueNumericKeyPopulation()
    {
        Assert.Equal(new[] { "Decimal", "Integer", "Rational" }, SymbolTable.BuiltInTypeNames.Where(ConversionLattice.IsNumeric).Order());
        Assert.Equal(72, OpaqueNumericKeyCells().Count());
        Assert.Equal(18, OpaqueInvalidNumericKeys().Count());
    }

    private static Type NumericHostType(string root) => root switch
    {
        "Integer" => typeof(long), "Decimal" => typeof(decimal), "Rational" => typeof(Rational),
        _ => throw new InvalidOperationException(root),
    };

    [Theory]
    [MemberData(nameof(OpaqueNumericKeyCells))]
    public void OpaqueNumericKeys_PreserveExactValues(string root, string kind, string route, string text)
    {
        var scalarType = NumericHostType(root);
        object scalar = root switch
        {
            "Integer" => (object)long.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
            "Decimal" => (object)decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture),
            "Rational" => Rational.ParseExact(text),
            _ => throw new InvalidOperationException(root),
        };
        var (argument, payload) = OpaquePayload(scalarType, "keys", scalar);
        var assembly = LoadAssembly($"module Test.ExactKeys\n{kind} Input<T> {{ Id: Integer, Amount: T }}");
        var type = assembly.GetType("Test.ExactKeys.Input`1")!.MakeGenericType(argument);
        var wire = "{\"Id\":1,\"Amount\":{\"" + text + "\":7}}";
        object model;
        if (route == "roundtrip")
        {
            var original = Activator.CreateInstance(type, 1L, payload)!;
            model = System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(original, type), type)!;
        }
        else model = route == "json" ? System.Text.Json.JsonSerializer.Deserialize(wire, type)!
            : Activator.CreateInstance(type, 1L, payload)!;
        var actual = Assert.IsAssignableFrom<System.Collections.IDictionary>(OpaqueProperty(model, "Amount"));
        Assert.Equal(scalar, Assert.Single(actual.Keys.Cast<object>()));
        Assert.Equal(7L, Assert.Single(actual.Values.Cast<object>()));
        Assert.Equal(wire, System.Text.Json.JsonSerializer.Serialize(model, type));
    }

    [Theory]
    [MemberData(nameof(OpaqueInvalidNumericKeys))]
    public void OpaqueNumericKeys_RejectInexactOrInvalidText(string root, string kind, string text)
    {
        var argument = typeof(Dictionary<,>).MakeGenericType(NumericHostType(root), typeof(long));
        var assembly = LoadAssembly($"module Test.InvalidKeys\n{kind} Input<T> {{ Id: Integer, Amount: T }}");
        var type = assembly.GetType("Test.InvalidKeys.Input`1")!.MakeGenericType(argument);
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(
            "{\"Id\":1,\"Amount\":{\"" + text + "\":7}}", type));
    }

    public static IEnumerable<object[]> OpaqueIntegerCells()
    {
        foreach (var kind in new[] { "shape", "entity" })
        foreach (var carrier in new[] { "scalar", "list", "values", "keys" })
        foreach (var route in new[] { "roundtrip", "json", "write" })
        foreach (var value in new[] { "0", "-1", "123456789012345678901234567890123456789", "-123456789012345678901234567890123456789" })
            yield return new object[] { kind, carrier, route, value };
    }

    public static Type[] ApproximateHostScalars() =>
        new[] { typeof(double).Assembly, typeof(System.Numerics.Complex).Assembly, typeof(System.Runtime.InteropServices.NFloat).Assembly }
            .Distinct().SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsPublic && type.IsValueType && !type.ContainsGenericParameters)
            .Where(type => type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(System.Numerics.IFloatingPointIeee754<>))
                || type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(System.Numerics.INumberBase<>))
                && !type.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(System.Numerics.INumber<>)))
            .OrderBy(type => type.FullName, StringComparer.Ordinal).ToArray();

    public static IEnumerable<object[]> OpaqueApproximateCells()
    {
        foreach (var type in ApproximateHostScalars())
        foreach (var kind in new[] { "shape", "entity" })
        foreach (var carrier in new[] { "scalar", "list", "values", "keys" })
        foreach (var route in new[] { "roundtrip", "json", "write" })
            yield return new object[] { type, kind, carrier, route };
    }

    [Fact]
    public void OpaqueIntegerPopulation() => Assert.Equal(96, OpaqueIntegerCells().Count());

    [Fact]
    public void OpaqueApproximatePopulation()
    {
        Assert.Equal(
            new[]
            {
                "System.Double",
                "System.Half",
                "System.Numerics.BFloat16",
                "System.Numerics.Complex",
                "System.Numerics.Decimal128",
                "System.Numerics.Decimal32",
                "System.Numerics.Decimal64",
                "System.Runtime.InteropServices.NFloat",
                "System.Single",
            },
            ApproximateHostScalars().Select(type => type.FullName));
        Assert.Equal(216, OpaqueApproximateCells().Count());
    }

    [Theory]
    [MemberData(nameof(OpaqueIntegerCells))]
    public void OpaqueIntegerBoundary_PreservesTheWholeValue(string kind, string carrier, string route, string digits)
    {
        var integer = System.Numerics.BigInteger.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        var (argument, payload) = OpaquePayload(typeof(System.Numerics.BigInteger), carrier, integer);
        var assembly = LoadAssembly($"module Test.OpaqueInteger\n{kind} Input<T> {{ Id: Integer, Amount: T }}");
        var type = assembly.GetType("Test.OpaqueInteger.Input`1")!.MakeGenericType(argument);
        var wire = "{\"Id\":1,\"Amount\":" + OpaqueJson(carrier, digits, digits) + "}";
        object model;
        if (route == "roundtrip")
        {
            var original = Activator.CreateInstance(type, 1L, payload)!;
            var serialized = System.Text.Json.JsonSerializer.Serialize(original, type);
            model = System.Text.Json.JsonSerializer.Deserialize(serialized, type)!;
        }
        else model = route == "json" ? System.Text.Json.JsonSerializer.Deserialize(wire, type)!
            : Activator.CreateInstance(type, 1L, payload)!;
        var actual = OpaqueProperty(model, "Amount")!;
        var observed = carrier switch
        {
            "scalar" => Assert.IsType<System.Numerics.BigInteger>(actual),
            "list" => Assert.Single(Assert.IsType<List<System.Numerics.BigInteger>>(actual)),
            "values" => Assert.Single(Assert.IsType<Dictionary<string, System.Numerics.BigInteger>>(actual)).Value,
            "keys" => Assert.Single(Assert.IsType<Dictionary<System.Numerics.BigInteger, long>>(actual)).Key,
            _ => throw new InvalidOperationException(carrier),
        };
        Assert.Equal(integer, observed);
        Assert.Equal(wire, System.Text.Json.JsonSerializer.Serialize(model, type));
    }

    [Theory]
    [InlineData("shape", "0.1")]
    [InlineData("entity", "0.1")]
    [InlineData("shape", "1e3")]
    [InlineData("entity", "1e3")]
    [InlineData("shape", "{\"IsZero\":false}")]
    [InlineData("entity", "{\"IsZero\":false}")]
    [InlineData("shape", "\"1.5\"")]
    [InlineData("entity", "\"1.5\"")]
    [InlineData("shape", "\"1/3\"")]
    [InlineData("entity", "\"1/3\"")]
    public void OpaqueIntegerBoundary_RejectsNonIntegerWireForms(string kind, string payload)
    {
        var assembly = LoadAssembly($"module Test.IntegerReject\n{kind} Input<T> {{ Id: Integer, Amount: T }}");
        var type = assembly.GetType("Test.IntegerReject.Input`1")!.MakeGenericType(typeof(System.Numerics.BigInteger));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize("{\"Id\":1,\"Amount\":" + payload + "}", type));
    }

    [Fact]
    public void OpaqueIntegerBoundary_MapsEveryJsonKind()
    {
        var assembly = LoadAssembly("module Test.IntegerKinds\nshape Input<T> { Amount: T }");
        var type = assembly.GetType("Test.IntegerKinds.Input`1")!.MakeGenericType(typeof(System.Numerics.BigInteger));
        var rows = new[] { ("123456789012345678901234567890", true), ("\"123456789012345678901234567890\"", true),
            ("{}", false), ("[]", false), ("true", false), ("false", false), ("null", false) };
        var observed = new List<System.Text.Json.JsonValueKind>();
        foreach (var (json, accepted) in rows)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            observed.Add(document.RootElement.ValueKind);
            var wire = "{\"Amount\":" + json + "}";
            if (accepted)
            {
                var value = System.Text.Json.JsonSerializer.Deserialize(wire, type)!;
                Assert.Equal(System.Numerics.BigInteger.Parse("123456789012345678901234567890"), OpaqueProperty(value, "Amount"));
            }
            else Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(wire, type));
        }
        Assert.Equal(Enum.GetValues<System.Text.Json.JsonValueKind>().Where(kind => kind != System.Text.Json.JsonValueKind.Undefined).Order(), observed.Order());
        Assert.Equal(2, rows.Count(row => row.Item2));
        Assert.Equal(5, rows.Count(row => !row.Item2));
    }

    [Theory]
    [MemberData(nameof(OpaqueApproximateCells))]
    public void OpaqueApproximateBoundary_RejectsEveryPlatformScalar(Type scalarType, string kind, string carrier, string route)
    {
        object scalar = scalarType.FullName switch
        {
            "System.Double" => 0.1d,
            "System.Single" => 0.1f,
            "System.Half" => (Half)0.1f,
            "System.Numerics.BFloat16" => (System.Numerics.BFloat16)0.1f,
            "System.Numerics.Decimal32" => System.Numerics.Decimal32.Parse("0.1", System.Globalization.CultureInfo.InvariantCulture),
            "System.Numerics.Decimal64" => System.Numerics.Decimal64.Parse("0.1", System.Globalization.CultureInfo.InvariantCulture),
            "System.Numerics.Decimal128" => System.Numerics.Decimal128.Parse("0.1", System.Globalization.CultureInfo.InvariantCulture),
            "System.Runtime.InteropServices.NFloat" => new System.Runtime.InteropServices.NFloat(0.1d),
            "System.Numerics.Complex" => new System.Numerics.Complex(1.25, 2.5),
            _ => throw new InvalidOperationException(scalarType.FullName),
        };
        var (argument, payload) = OpaquePayload(scalarType, carrier, scalar);
        var assembly = LoadAssembly($"module Test.OpaqueApproximate\n{kind} Input<T> {{ Id: Integer, Amount: T }}");
        var type = assembly.GetType("Test.OpaqueApproximate.Input`1")!.MakeGenericType(argument);
        if (route == "roundtrip")
        {
            var model = Activator.CreateInstance(type, 1L, payload)!;
            Assert.Throws<System.Text.Json.JsonException>(() =>
                System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(model, type), type));
        }
        else if (route == "json")
        {
            var scalarJson = scalarType == typeof(System.Numerics.Complex) ? "{\"Real\":0.1,\"Imaginary\":0.2}"
                : scalarType == typeof(System.Runtime.InteropServices.NFloat) ? "{\"Value\":0.1}" : "0.1234567890123456789012345678901";
            var wire = "{\"Id\":1,\"Amount\":" + OpaqueJson(carrier, scalarJson, "0.1234567890123456789012345678901") + "}";
            Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(wire, type));
        }
        else
        {
            var model = Activator.CreateInstance(type, 1L, payload)!;
            Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Serialize(model, type));
        }
    }

    private static object? OpaqueProperty(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);

    private static (Type Type, object Payload) OpaquePayload(Type scalarType, string carrier, object scalar)
    {
        var type = carrier switch
        {
            "scalar" => scalarType,
            "list" => typeof(List<>).MakeGenericType(scalarType),
            "values" => typeof(Dictionary<,>).MakeGenericType(typeof(string), scalarType),
            "keys" => typeof(Dictionary<,>).MakeGenericType(scalarType, typeof(long)),
            _ => throw new InvalidOperationException(carrier),
        };
        if (carrier == "scalar") return (type, scalar);
        var payload = Activator.CreateInstance(type)!;
        if (payload is System.Collections.IList list) list.Add(scalar);
        else if (carrier == "values") ((System.Collections.IDictionary)payload).Add("one", scalar);
        else ((System.Collections.IDictionary)payload).Add(scalar, 7L);
        return (type, payload);
    }

    private static string OpaqueJson(string carrier, string value, string key) => carrier switch
    {
        "scalar" => value,
        "list" => "[" + value + "]",
        "values" => "{\"one\":" + value + "}",
        "keys" => "{\"" + key + "\":7}",
        _ => throw new InvalidOperationException(carrier),
    };

    [Fact]
    public void ExactJsonOptions_ReuseMetadataWithHostResolver()
    {
        var assembly = LoadAssembly("module Test.Options\nshape Box<T> { Amount: T }");
        var support = assembly.GetType("Test.Options.__TrulicParseSupport")!;
        var exactOptions = support.GetMethod("ExactOptions", BindingFlags.NonPublic | BindingFlags.Static)!;
        // Options the host can no longer change are derived once and kept, so
        // their metadata is built once, whatever else the process holds.
        var resolver = new CountingResolver();
        var host = new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = resolver };
        host.MakeReadOnly();
        var kept = (System.Text.Json.JsonSerializerOptions)exactOptions.Invoke(null, [host])!;
        for (var i = 0; i < 3; i++)
        {
            var options = (System.Text.Json.JsonSerializerOptions)exactOptions.Invoke(null, [host])!;
            Assert.Same(kept, options);
            Assert.Equal("{\"Name\":\"test\"}", System.Text.Json.JsonSerializer.Serialize(new MetadataValue("test"), options));
        }
        Assert.Equal(1, resolver.Counts[typeof(MetadataValue)]);
        var source = new System.Text.Json.JsonSerializerOptions { TypeInfoResolver = new CountingResolver() };
        source.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        var changed = (System.Text.Json.JsonSerializerOptions)exactOptions.Invoke(null, [source])!;
        Assert.Equal("{\"name\":\"test\"}", System.Text.Json.JsonSerializer.Serialize(new MetadataValue("test"), changed));
        source.MakeReadOnly();
        var frozen = (System.Text.Json.JsonSerializerOptions)exactOptions.Invoke(null, [source])!;
        var nested = (System.Text.Json.JsonSerializerOptions)exactOptions.Invoke(null, [frozen])!;
        Assert.Same(frozen, nested);
        Assert.Equal(4, frozen.Converters.Count);
        var numericFactory = Assert.IsAssignableFrom<System.Text.Json.Serialization.JsonConverterFactory>(frozen.Converters[0]);
        var exact = new[] { typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong),
            typeof(Int128), typeof(UInt128), typeof(decimal), typeof(System.Numerics.BigInteger), typeof(Rational), typeof(char), typeof(string), typeof(bool) };
        Assert.Equal(16, exact.Length);
        Assert.All(exact, type => Assert.False(numericFactory.CanConvert(type)));
        var unsupported = ApproximateHostScalars().Concat(new[] { typeof(IntPtr), typeof(UIntPtr) }).ToArray();
        Assert.Equal(11, unsupported.Length);
        Assert.All(unsupported, type => Assert.True(numericFactory.CanConvert(type)));
        var partial = new System.Text.Json.JsonSerializerOptions();
        partial.Converters.Add(frozen.Converters[2]);
        var repaired = (System.Text.Json.JsonSerializerOptions)exactOptions.Invoke(null, [partial])!;
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Serialize(0.1d, repaired));
        Parallel.For(0, 16, _ => Assert.Equal("{\"name\":\"test\"}",
            System.Text.Json.JsonSerializer.Serialize(new MetadataValue("test"), nested)));
    }

    private sealed record MetadataValue(string Name);
    private sealed class CountingResolver : System.Text.Json.Serialization.Metadata.IJsonTypeInfoResolver
    {
        private readonly System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver _inner = new();
        public Dictionary<Type, int> Counts { get; } = new();
        public System.Text.Json.Serialization.Metadata.JsonTypeInfo? GetTypeInfo(Type type, System.Text.Json.JsonSerializerOptions options)
        {
            Counts[type] = Counts.GetValueOrDefault(type) + 1;
            return _inner.GetTypeInfo(type, options);
        }
    }

    private static readonly Lazy<Assembly> WeightedSettlement = new(() =>
        LoadAssembly(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", "WeightedSettlement.trulic"))));

    private static object Get(object value, string name) => OpaqueProperty(value, name)!;

    [Fact]
    public void WeightedSettlement_AllocatePaysWholeCentsAndRetainsExactEntitlement()
    {
        var assembly = WeightedSettlement.Value;
        var money = assembly.GetType("Examples.WeightedSettlement.Money")!;
        var allocate = assembly.GetType("Examples.WeightedSettlement.WeightedSettlementFunctions")!.GetMethod("Allocate")!;
        var zeroWeight = assembly.GetType("Examples.WeightedSettlement.AllocationError+Variants+ZeroWeight")!;
        var negativeWeight = assembly.GetType("Examples.WeightedSettlement.AllocationError+Variants+NegativeWeight")!;

        object Allocate(int cents, int first, int second) => allocate.Invoke(null,
            [Activator.CreateInstance(money, new Rational(cents, 100)), (Rational)first, (Rational)second])!;

        static (BigInteger, BigInteger) Fraction(int numerator, int denominator)
        {
            var gcd = BigInteger.GreatestCommonDivisor(numerator, denominator);
            return (numerator / gcd, denominator / gcd);
        }

        static (BigInteger, BigInteger) Parts(Rational value) => (value.Numerator, value.Denominator);

        int successes = 0, rejections = 0;
        for (int cents = 0; cents <= 100; cents++)
        for (int first = 0; first <= 4; first++)
        for (int second = 0; second <= 4; second++)
        {
            var result = Allocate(cents, first, second);
            int weight = first + second;
            if (weight == 0)
            {
                Assert.Equal(true, Get(result, "IsError"));
                Assert.IsType(zeroWeight, Get(result, "Error"));
                rejections++;
                continue;
            }

            Assert.Equal(true, Get(result, "IsOk"));
            var settlement = Get(result, "Value");
            int firstCents = cents * first / weight;
            var expected = (
                Fraction(firstCents, 100),
                Fraction(cents - firstCents, 100),
                Fraction(cents * first, 100 * weight));
            var actual = (
                Parts((Rational)Get(Get(settlement, "First"), "Value")),
                Parts((Rational)Get(Get(settlement, "Second"), "Value")),
                Parts((Rational)Get(settlement, "ExactFirst")));
            if (expected != actual)
                Assert.Fail($"Allocate(total cents = {cents}, weights = ({first}, {second})) " +
                    $"expected (First, Second, ExactFirst) {expected}, got {actual}");
            successes++;
        }
        Assert.Equal((2424, 101), (successes, rejections));

        foreach (var (first, second, message) in new[] { (-1, 2, "1st"), (1, -1, "2nd"), (-1, -2, "1st") })
        {
            var result = Allocate(5, first, second);
            Assert.Equal(true, Get(result, "IsError"));
            var error = Get(result, "Error");
            Assert.IsType(negativeWeight, error);
            Assert.Equal(message, Get(error, "Message"));
        }
    }

    [Fact]
    public void WeightedSettlement_ExactHostInputSettlesAndSerializesWithoutLoss()
    {
        var assembly = WeightedSettlement.Value;
        var requestType = assembly.GetType("Examples.WeightedSettlement.AllocationRequest")!;
        var allocate = assembly.GetType("Examples.WeightedSettlement.WeightedSettlementFunctions")!.GetMethod("AllocateStored")!;
        object Parse(object total, object first, object second) => requestType.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!.Invoke(null,
            [new Dictionary<string, object?> { ["Total"] = total, ["FirstWeight"] = first, ["SecondWeight"] = second }])!;
        foreach (var weights in new (object First, object Second)[]
        {
            (0.1m, 0.2m), ("1/1000003", "2/1000003"),
            (new Rational(System.Numerics.BigInteger.Pow(10, 100)), new Rational(2 * System.Numerics.BigInteger.Pow(10, 100))),
        })
        {
            var parsed = Parse(10m, weights.First, weights.Second);
            Assert.Equal(true, Get(parsed, "IsSuccess"));
            var result = allocate.Invoke(null, [Get(parsed, "Value")])!;
            Assert.Equal(true, Get(result, "IsOk"));
            var settled = Get(result, "Value");
            Assert.Equal(3.33m, Get(settled, "First"));
            Assert.Equal(6.67m, Get(settled, "Second"));
            Assert.Equal(new Rational(10, 3), Get(settled, "ExactFirst"));
            Assert.Equal(10m, (decimal)Get(settled, "First") + (decimal)Get(settled, "Second"));
            Assert.Equal("{\"First\":3.33,\"Second\":6.67,\"ExactFirst\":\"10/3\"}",
                System.Text.Json.JsonSerializer.Serialize(settled, settled.GetType()));
        }
        foreach (var approximate in new object[] { 0.1d, 0.1f })
        {
            var parsed = Parse(10m, approximate, 1m);
            Assert.Equal(false, Get(parsed, "IsSuccess"));
            var error = Assert.Single((IEnumerable<ParseError>)Get(parsed, "Errors"));
            Assert.Equal(("FirstWeight", "InvalidFormat"), (error.Path, error.Code));
        }
        Assert.Equal(false, Get(Parse(0.001m, 1m, 1m), "IsSuccess"));
        foreach (var (first, second, expected) in new[]
        {
            (-1m, 2m, "NegativeWeight { Message = \"1st\" }"),
            (1m, -2m, "NegativeWeight { Message = \"2nd\" }"),
            (0m, 0m, "ZeroWeight { }"),
        })
        {
            var parsed = Parse(10m, first, second);
            Assert.Equal(true, Get(parsed, "IsSuccess"));
            var result = allocate.Invoke(null, [Get(parsed, "Value")])!;
            Assert.Equal(true, Get(result, "IsError"));
            Assert.Equal(expected, Get(result, "Error").ToString());
        }
    }

    [Fact]
    public void RationalRuntimeType_CannotBeCapturedByAUserNamespaceHead()
    {
        var assembly = LoadAssembly("""
            module Capture
            shape Trulic { Value: Integer }
            pure Third(): Rational {
              return 1 / 3

              verify "third" { () == 1 / 3 }
            }
            """);
        Assert.Equal(new Rational(1, 3), assembly.GetType("Capture.CaptureFunctions")!.GetMethod("Third")!.Invoke(null, null));
    }

    [Theory]
    [InlineData("Integer", "1.5", false)]
    [InlineData("Integer", "1.0", true)]
    [InlineData("Decimal", "1.0000000000000000000000000000001", false)]
    [InlineData("Decimal", "1.00", true)]
    [InlineData("Rational", "1.5", false)]
    [InlineData("Rational", "1.0", true)]
    public void NumericLiteralComparison_WidensExactlyWithoutNarrowingTheLiteral(string type, string literal, bool expected)
    {
        var assembly = LoadAssembly($$"""
            module Test.ExactComparison
            pure Equal(x: {{type}}): Boolean
            {
              return x == {{literal}}

              verify "one" { (1) == {{expected.ToString().ToLowerInvariant()}} }
            }
            """);
        object input = type switch { "Integer" => (object)1L, "Decimal" => (object)1m, _ => new Rational(1) };
        Assert.Equal(expected, assembly.GetType("Test.ExactComparison.ExactComparisonFunctions")!.GetMethod("Equal")!.Invoke(null, [input]));
    }

    [Theory]
    [InlineData("Integer")]
    [InlineData("Decimal")]
    [InlineData("Rational")]
    public void NumericFold_DestinationDoesNotChooseArithmeticOrOverflow(string destination)
    {
        var assembly = LoadAssembly($$"""
            module Test.FoldDestination
            pure Total(xs: List<Integer>): {{destination}}
            {
              return xs.fold(0, (acc, item) => acc + item)

              verify "sum" { ([1, 2]) == 3 }
            }
            """);
        var total = assembly.GetType("Test.FoldDestination.FoldDestinationFunctions")!.GetMethod("Total")!;
        object expected = destination switch { "Integer" => (object)3L, "Decimal" => (object)3m, _ => new Rational(3) };
        Assert.Equal(expected, total.Invoke(null, [TrulicList.Of(1L, 2L)]));
        Assert.IsType<OverflowException>(Assert.Throws<TargetInvocationException>(() => total.Invoke(null,
            [TrulicList.Of(long.MaxValue, 1L)])).InnerException);
    }

    /// <summary>An Integer seed widens to Rational where a branch of the step adds a fractional value, in each branch
    /// form (§3.3).</summary>
    [Theory]
    [InlineData("x == 0 ? acc + 1.5 : acc")]
    [InlineData("match x {\n    0 => acc + 1.5\n    n => acc + n - n\n  }")]
    [InlineData("match x {\n    0 => acc + 1.5\n    n => n == 1 ? acc : acc + n\n  }")]
    [InlineData("{\n    if (x == 0) {\n      return acc + 1.5\n    }\n    return acc\n  }")]
    [InlineData("{\n    if (x == 0) {\n      let more = acc + 1.5\n      return more\n    }\n    return acc\n  }")]
    public void AnIntegerSeed_WidensToTheRationalBranchOfTheStep(string step)
    {
        var total = LoadFunction($$"""
            module Test.FoldWidens
            pure Total(xs: List<Integer>): Rational
            {
              return xs.fold(0, (acc, x) => {{step}})

              verify "v" {
                ([1, 0, 0]) == 3
                ([1]) == 0
              }
            }
            """, "Test.FoldWidens.FoldWidensFunctions", "Total");
        Assert.Equal(new Rational(3), total.Invoke(null, [TrulicList.Of(1L, 0L, 0L)]));
    }

    /// <summary>Numeric branches that enter different cases of a union keep their own types; only a fold step's
    /// branches meet at a numeric join.</summary>
    [Fact]
    public void NumericBranches_EnterTheirOwnUnionCases()
    {
        var pick = LoadFunction("""
            module Test.UnionArms

            union Choice(Integer, Decimal)

            pure Pick(c: Boolean, u: Integer, d: Decimal): Choice
            {
              return match c {
                true => u
                _ => d
              }

              verify "v" {
                (true, 1, 2.5) == 1
                (false, 1, 2.5) == Choice.Decimal(2.5)
              }
            }
            """, "Test.UnionArms.UnionArmsFunctions", "Pick");
        Assert.Equal(("1", "2.5"), (pick.Invoke(null, [true, 1L, 2.5m])!.ToString()!, pick.Invoke(null, [false, 1L, 2.5m])!.ToString()!));
    }

    /// <summary>A `return` in a block lambda gives the callback's value, also from a `match` arm, and is not the
    /// rejecting function's result (#1670).</summary>
    [Fact]
    public void BlockLambdas_ReturnTheCallbackValue_InsideARejectingFunction()
    {
        var assembly = LoadAssembly("""
            module Test.BlockLambda

            error E {
              Empty
            }

            union Size {
              Small
              Large
            }

            pure Label(xs: List<Integer>, cut: Integer): List<String>
              rejects E
              check xs.Length > 0 rejects E.Empty
            {
              return xs.map(x => {
                let size = x < cut ? Size.Small : Size.Large
                match size {
                  Small => {
                    return "small"
                  }
                  Large => {
                    return "large"
                  }
                }
              })

              verify "labels" {
                ([1, 5], 4) == ["small", "large"]
                ([], 4) rejects E.Empty
              }
            }

            pure Capped(xs: List<Integer>, cap: Integer): Integer
            {
              return xs.fold(0, (acc, x) => {
                if (x > cap) {
                  return acc + cap
                }
                return acc + x
              })

              verify "caps" {
                ([1, 9, 2], 5) == 8
              }
            }
            """);
        var functions = assembly.GetType("Test.BlockLambda.BlockLambdaFunctions")!;

        var labelled = functions.GetMethod("Label")!.Invoke(null, [TrulicList.Of(1L, 5L, 3L), 4L])!;
        Assert.Equal(false, Get(labelled, "IsError"));
        Assert.Equal(["small", "large", "small"], ((IEnumerable<string>)Get(labelled, "Value")).ToArray());
        Assert.Equal(true, Get(functions.GetMethod("Label")!.Invoke(null, [TrulicList.Of<long>(), 4L])!, "IsError"));
        Assert.Equal(9L, functions.GetMethod("Capped")!.Invoke(null, [TrulicList.Of(1L, 9L, 3L), 5L]));

        static object Get(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value)!;
    }

    /// <summary>The returns of a block lambda convert to the callback's value: to the slot the call fills, and to the
    /// join of the returns, numeric or of lists, where no slot gives one (#1670).</summary>
    [Fact]
    public void BlockLambdas_ConvertTheirReturns_ToTheCallbackValue()
    {
        var assembly = LoadAssembly("""
            module Test.BlockJoin

            pure Widen(xs: List<Integer>): List<Rational>
            {
              return xs.map(x => {
                return x
              })

              verify "v" {
                ([1, 2]) == [1, 2]
              }
            }

            pure Mixed(xs: List<Integer>): Rational
            {
              return xs.sum(x => {
                if (x > 0) {
                  return x
                }
                return 1.5
              })

              verify "v" {
                ([1, 0]) == 2.5
              }
            }

            pure Lists(xs: List<Integer>): Rational
            {
              return xs.map(x => {
                if (x == 0) {
                  return [1.5]
                }
                return [x]
              }).sum(ys => ys.sum(y => y))

              verify "v" {
                ([1, 0, 2]) == 4.5
              }
            }

            pure Nested(xs: List<Integer>): List<List<Decimal>>
            {
              return xs.map(x => {
                return [x]
              })

              verify "v" {
                ([1]) == [[1]]
              }
            }
            """);
        var functions = assembly.GetType("Test.BlockJoin.BlockJoinFunctions")!;

        var widened = (IEnumerable<Rational>)functions.GetMethod("Widen")!.Invoke(null, [TrulicList.Of(1L, 2L)])!;
        Assert.Equal([new Rational(1), new Rational(2)], widened.ToArray());
        Assert.Equal(new Rational(5, 2), functions.GetMethod("Mixed")!.Invoke(null, [TrulicList.Of(1L, 0L)]));
        Assert.Equal(new Rational(9, 2), functions.GetMethod("Lists")!.Invoke(null, [TrulicList.Of(1L, 0L, 2L)]));
        var nested = (TrulicList<TrulicList<decimal>>)functions.GetMethod("Nested")!.Invoke(null, [TrulicList.Of(1L, 3L)])!;
        Assert.Equal([[1m], [3m]], nested.Select(inner => inner.ToArray()).ToArray());
    }

    [Fact]
    public void RationalLiteral_ContextRetainsAllDigits()
    {
        var method = LoadFunction("""
            module Test.Literal
            pure Value(): Rational
            {
              return 10000000000000000000000000000000000000001

              verify "literal" { () == 10000000000000000000000000000000000000001 }
            }
            """, "Test.Literal.LiteralFunctions", "Value");
        Assert.Equal(new Rational(System.Numerics.BigInteger.Pow(10, 40) + 1), method.Invoke(null, null));
    }
    [Fact]
    public void RationalGenericWire_DoesNotBypassNumericBoundaries()
    {
        var assembly = LoadAssembly("module Test.GenericWire\nshape Box<T> { Values: Map<String, T> }");
        var box = assembly.GetType("Test.GenericWire.Box`1")!;
        var decimalBox = box.MakeGenericType(typeof(decimal));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(
            "{\"Values\":{\"amount\":0.1234567890123456789012345678901}}", decimalBox));
        var nestedDecimalBox = box.MakeGenericType(typeof(List<decimal>));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(
            "{\"Values\":{\"amount\":[0.1234567890123456789012345678901]}}", nestedDecimalBox));
        foreach (var approximate in new[] { typeof(double), typeof(float) })
            Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(
                "{\"Values\":{\"amount\":0.1}}", box.MakeGenericType(approximate)));
        var rationalBox = box.MakeGenericType(typeof(Rational));
        var value = System.Text.Json.JsonSerializer.Deserialize("{\"Values\":{\"amount\":\"1/3\"}}", rationalBox)!;
        Assert.Equal("{\"Values\":{\"amount\":\"1/3\"}}", System.Text.Json.JsonSerializer.Serialize(value, rationalBox));
    }
    [Fact]
    public void RationalJsonIngress_DoesNotTurnNumbersIntoStrings()
    {
        var assembly = LoadAssembly("module Test.JsonKind\nshape Label { Text: String }");
        using var json = System.Text.Json.JsonDocument.Parse("0.123");
        var result = assembly.GetType("Test.JsonKind.Label")!.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!
            .Invoke(null, [new Dictionary<string, object?> { ["Text"] = json.RootElement }])!;
        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
        var errors = Assert.IsAssignableFrom<IEnumerable<ParseError>>(result.GetType().GetProperty("Errors")!.GetValue(result));
        Assert.Equal("InvalidFormat", Assert.Single(errors).Code);
    }
    [Fact]
    public void RationalHostBoundary_PreservesInputsAndRejectsApproximation()
    {
        var assembly = LoadAssembly("""
            module Test.RationalIngress
            shape Input { Amount: Rational }
            shape DecimalInput { Amount: Decimal }
            """);
        object Parse(string name, object input) => assembly.GetType("Test.RationalIngress." + name)!
            .GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!.Invoke(null, [new Dictionary<string, object?> { ["Amount"] = input }])!;
        object Value(object result)
        {
            Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
            return result.GetType().GetProperty("Value")!.GetValue(result)!;
        }
        Rational Amount(object input)
        {
            var value = Value(Parse("Input", input));
            return (Rational)value.GetType().GetProperty("Amount")!.GetValue(value)!;
        }
        Assert.Equal(new Rational(1, 3), Amount(new Rational(1, 3)));
        Assert.Equal(new Rational(1, 10), Amount(0.1m));
        var supplied = 0.1000000000000000055511151231m;
        var suppliedExpected = new Rational(System.Numerics.BigInteger.Parse("1000000000000000055511151231"), System.Numerics.BigInteger.Pow(10, 28));
        Assert.Equal(suppliedExpected, Amount(supplied));
        Assert.NotEqual(new Rational(1, 10), Amount(supplied));
        Assert.Equal(new Rational(1, 3), Amount("1/3"));
        var instance = Value(Parse("Input", "1/3"));
        Assert.Equal("{\"Amount\":\"1/3\"}", System.Text.Json.JsonSerializer.Serialize(instance, instance.GetType()));
        using var json = System.Text.Json.JsonDocument.Parse("0.1234567890123456789012345678901");
        Assert.Equal(Rational.ParseExact("0.1234567890123456789012345678901"), Amount(json.RootElement));
        foreach (var input in new object[] { 0.1d, 0.1f, "1e-3", "1/0" })
        {
            var result = Parse("Input", input);
            Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!);
            var errors = Assert.IsAssignableFrom<IEnumerable<ParseError>>(result.GetType().GetProperty("Errors")!.GetValue(result));
            var error = Assert.Single(errors);
            Assert.Equal("Amount", error.Path);
            Assert.Equal("InvalidFormat", error.Code);
        }
        var decimalResult = Parse("DecimalInput", json.RootElement);
        Assert.False((bool)decimalResult.GetType().GetProperty("IsSuccess")!.GetValue(decimalResult)!);
    }

    [Fact]
    public void RationalPipeline_PreservesExactValuesAndExplicitConversions()
    {
        var assembly = LoadAssembly("""
            module Test.RationalPath
            type Part: Rational
            pure Alias(x: Part): Rational
            {
              return x * 0.5

              verify "alias" { (0.5) == 0.25 }
            }
            pure TinyGrid(): Rational
            {
              return 1 / 3 rounded Floor by 0.0000000000000000000000000000000000000001

              verify "tiny" { () == 0.3333333333333333333333333333333333333333 }
            }
            pure ThroughList(): List<Rational>
            {
              return [1, 2].map(x => x / 3)

              verify "mapped" { () == [1 / 3, 2 / 3] }
            }
            pure Joined(flag: Boolean): Rational
            {
              return flag ? 1 / 3 : 1

              verify "branches" {
                (true) == 1 / 3
                (false) == 1
              }
            }
            pure Third(): Rational
            {
              let share = 1 / 3; return share

              verify "third" { () == 1 / 3 }
            }
            pure Product(a: Decimal, b: Decimal): Rational
            {
              return a * b

              verify "product" { (0.1, 0.2) == 0.02 }
            }
            pure Settle(): Decimal
            {
              let share = 1 / 3; return (share rounded HalfEven by 0.01).toDecimalExact()

              verify "settled" { () == 0.33 }
            }
            pure Whole(): Integer
            {
              return (1 / 3 rounded Ceiling to 0).toIntegerExact()

              verify "whole" { () == 1 }
            }
            pure Fold(xs: List<Integer>): Rational
            {
              return xs.fold(0, (acc, x) => acc + x)

              verify "sum" { ([1, 2]) == 3 }
            }
            pure Overflow(a: Integer): Rational
            {
              return a + 1

              verify "one" { (1) == 2 }
            }
            pure Narrow(x: Rational): Decimal
            {
              return x.toDecimalExact()

              verify "exact" { (0.25) == 0.25 }
            }
            """);
        var type = assembly.GetType("Test.RationalPath.RationalPathFunctions")!;
        var part = Activator.CreateInstance(assembly.GetType("Test.RationalPath.Part")!, new Rational(1, 2));
        Assert.Equal(new Rational(1, 4), type.GetMethod("Alias")!.Invoke(null, [part]));
        Assert.Equal(Rational.ParseExact("0.3333333333333333333333333333333333333333"), type.GetMethod("TinyGrid")!.Invoke(null, null));
        Assert.Equal(TrulicList.Of(new Rational(1, 3), new Rational(2, 3)), type.GetMethod("ThroughList")!.Invoke(null, null));
        Assert.Equal(new Rational(1, 3), type.GetMethod("Joined")!.Invoke(null, [true]));
        Assert.Equal(new Rational(1), type.GetMethod("Joined")!.Invoke(null, [false]));
        Assert.Equal(new Rational(1, 3), type.GetMethod("Third")!.Invoke(null, null));
        Assert.Equal(new Rational(1, System.Numerics.BigInteger.Pow(10, 40)),
            type.GetMethod("Product")!.Invoke(null, [0.00000000000000000001m, 0.00000000000000000001m]));
        Assert.Equal(0.33m, type.GetMethod("Settle")!.Invoke(null, null));
        Assert.Equal(1L, type.GetMethod("Whole")!.Invoke(null, null));
        Assert.IsType<OverflowException>(Assert.Throws<TargetInvocationException>(() =>
            type.GetMethod("Fold")!.Invoke(null, [TrulicList.Of(long.MaxValue, 1L)])).InnerException);
        Assert.IsType<OverflowException>(Assert.Throws<TargetInvocationException>(() =>
            type.GetMethod("Overflow")!.Invoke(null, [long.MaxValue])).InnerException);
        Assert.IsType<InvalidOperationException>(Assert.Throws<TargetInvocationException>(() =>
            type.GetMethod("Narrow")!.Invoke(null, [new Rational(1, 3)])).InnerException);
    }

    [Fact]
    public void EmittedIntegerModuloAndRemainder_ExecuteAcrossAllQuadrantsAndBoundaries()
    {
        var assembly = LoadAssembly("""
            module Test.IntModRem

            error MathError { Zero }

            pure ModOp(a: Integer, b: Integer): Integer
              rejects MathError
              check b != 0 rejects MathError.Zero
            {
              return a.mod(b)

              verify "quadrants" {
                (7, 3) == 1
                (-7, 3) == 2
                (7, -3) == 1
                (-7, -3) == 2
                (7, 0) rejects MathError.Zero
              }
            }

            pure RemOp(a: Integer, b: Integer): Integer
              rejects MathError
              check b != 0 rejects MathError.Zero
            {
              return a.rem(b)

              verify "quadrants" {
                (7, 3) == 1
                (-7, 3) == -1
                (7, -3) == 1
                (-7, -3) == -1
                (7, 0) rejects MathError.Zero
              }
            }
            """);
        var type = assembly.GetType("Test.IntModRem.IntModRemFunctions")!;
        var mod = type.GetMethod("ModOp")!;
        var rem = type.GetMethod("RemOp")!;

        object Unwrap(object? result) => result!.GetType().GetProperty("Value")!.GetValue(result)!;

        Assert.Equal(1L, Unwrap(mod.Invoke(null, [7L, 3L])));
        Assert.Equal(2L, Unwrap(mod.Invoke(null, [-7L, 3L])));
        Assert.Equal(1L, Unwrap(mod.Invoke(null, [7L, -3L])));
        Assert.Equal(2L, Unwrap(mod.Invoke(null, [-7L, -3L])));
        Assert.Equal(0L, Unwrap(mod.Invoke(null, [long.MinValue, -1L])));
        Assert.Equal(0L, Unwrap(mod.Invoke(null, [long.MinValue, 2L])));
        Assert.Equal(long.MaxValue, Unwrap(mod.Invoke(null, [-1L, long.MinValue])));

        Assert.Equal(1L, Unwrap(rem.Invoke(null, [7L, 3L])));
        Assert.Equal(-1L, Unwrap(rem.Invoke(null, [-7L, 3L])));
        Assert.Equal(1L, Unwrap(rem.Invoke(null, [7L, -3L])));
        Assert.Equal(-1L, Unwrap(rem.Invoke(null, [-7L, -3L])));
        Assert.Equal(0L, Unwrap(rem.Invoke(null, [long.MinValue, -1L])));
        Assert.Equal(0L, Unwrap(rem.Invoke(null, [long.MinValue, 2L])));
        Assert.Equal(-1L, Unwrap(rem.Invoke(null, [-1L, long.MinValue])));
    }

    [Fact]
    public void EmittedFunction_ExecutesAndReturnsExpectedResult()
    {
        var module = TrulicParser.Parse("""
            module Test.Exec

            pure Add(a: Integer, b: Integer): Integer
            {
              return a + b

              verify "Add sums its operands" {
                (17, 25) == 42
              }
            }
            """);

        // Run the analysis stage the codegen pipeline depends on: a module
        // that fails contract/semantic checks must never reach emission.
        var analysis = SemanticAnalyzer.Analyze([module]);
        var analysisErrors = analysis.Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        Assert.NotEmpty(emitted);

        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        var assembly = Assembly.Load(peStream.ToArray());

        // module Test.Exec -> namespace Test.Exec; functions are static
        // methods on the <LastSegment>Functions class.
        var functionsType = assembly.GetType("Test.Exec.ExecFunctions");
        Assert.NotNull(functionsType);

        var add = functionsType!.GetMethod("Add", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(add);

        var result = add!.Invoke(null, new object[] { 17L, 25L });

        Assert.NotNull(result);
        Assert.Equal(42L, (long)result!);
    }

    [Fact]
    public void IntegerOverflow_Throws_RatherThanWrapping()
    {
        // The "guarded arithmetic" contract: an Integer sum past long.MaxValue
        // must throw OverflowException, not silently wrap to a negative value.
        // This is what makes a verified-over-unbounded-integers function safe
        // at the generated-code boundary.
        var add = LoadFunction("""
            module Test.Guard

            pure AddOne(x: Integer): Integer
            {
              return x + 1

              verify "adds one" { (1) == 2 }
            }
            """, "Test.Guard.GuardFunctions", "AddOne");

        // A non-overflowing call returns normally.
        Assert.Equal(2L, (long)add.Invoke(null, new object[] { 1L })!);

        // Overflow surfaces as OverflowException (unwrapped from reflection).
        var ex = Assert.Throws<TargetInvocationException>(
            () => add.Invoke(null, new object[] { long.MaxValue }));
        Assert.IsType<OverflowException>(ex.InnerException);
    }

    [Fact]
    public void ConstrainedAlias_CastFromItsBase_RejectsInvalidValue()
    {
        // #371: "valid by construction" must hold at every public path, and the
        // `(Money)value` cast is one.
        var assembly = LoadAssembly("""
            module Test.Alias

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            """);

        var moneyType = assembly.GetType("Test.Alias.Money");
        Assert.NotNull(moneyType);

        var fromDecimal = moneyType!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Explicit"
                && m.ReturnType == moneyType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(decimal));

        // A valid value converts.
        var ok = fromDecimal.Invoke(null, new object[] { 100m });
        Assert.NotNull(ok);

        var ex = Assert.Throws<TargetInvocationException>(
            () => fromDecimal.Invoke(null, new object[] { -100m }));
        Assert.IsType<AliasValidationException>(ex.InnerException);
    }

    [Fact]
    public void ConstrainedAlias_HostConstructorAndWith_RunTheCheck()
    {
        // #974: host C# reaches an alias through its constructor and `with`
        // as well as the conversion. Every one of them runs the check;
        // `default(T)` is the one construction that runs no code (§3.3).
        var emitted = EmitModules("""
            module Test.HostAlias

            type Money: Decimal
              check value >= 0.0 rejects InvalidMoney("Money cannot be negative")
            type Stamp: Instant
            type Recent: Instant
              check value >= Instant("2000-01-01T00:00:00Z") rejects TooOld("Recent starts in 2000")
            type UtcText: Instant
              check value.Text.endsWith("+00:00") rejects NotUtc("checks read the stored UTC value")
            """);
        var host = """
            using Test.HostAlias;

            public static class HostProbe
            {
                public static string Run()
                {
                    var ok = new Money(5m);
                    var stamp = new Stamp(new global::System.DateTimeOffset(2026, 1, 2, 3, 0, 0, global::System.TimeSpan.FromHours(2)));
                    ok.Deconstruct(out var payload);
                    return string.Join("\n", new[]
                    {
                        "ctor valid: " + Try(() => new Money(5m).Value.ToString()),
                        "ctor invalid: " + Try(() => new Money(-1m).Value.ToString()),
                        "with valid: " + Try(() => (ok with { Value = 7m }).Value.ToString()),
                        "with invalid: " + Try(() => (ok with { Value = -1m }).Value.ToString()),
                        "conversion invalid: " + Try(() => ((Money)(-1m)).Value.ToString()),
                        "deconstruct: " + payload,
                        "instant ctor: " + stamp.Value.Offset,
                        "instant with: " + (stamp with { Value = stamp.Value.ToOffset(global::System.TimeSpan.FromHours(5)) }).Value.Offset,
                        "checked instant ctor: " + Try(() => new Recent(stamp.Value).Value.Offset.ToString()),
                        "checked instant offset: " + Try(() => new UtcText(new global::System.DateTimeOffset(2026, 1, 2, 3, 0, 0, global::System.TimeSpan.FromHours(2))).Value.Offset.ToString()),
                        "checked instant invalid: " + Try(() => new Recent(new global::System.DateTimeOffset(1999, 12, 31, 0, 0, 0, global::System.TimeSpan.Zero)).Value.ToString()),
                        "default: " + Try(() => default(Money).Value.ToString()),
                        "parameterless: " + Try(() => new Money().Value.ToString()),
                    });
                }

                private static string Try(global::System.Func<string> build)
                {
                    try { return "ok " + build(); }
                    catch (global::Trulic.Runtime.AliasValidationException e) { return "refused " + e.Error.Code; }
                }
            }
            """;
        var assembly = CompileEmitted([.. emitted, ("HostProbe.cs", host)]);

        var run = assembly.GetType("HostProbe")!.GetMethod("Run")!;
        Assert.Equal(
            """
            ctor valid: ok 5
            ctor invalid: refused InvalidMoney
            with valid: ok 7
            with invalid: refused InvalidMoney
            conversion invalid: refused InvalidMoney
            deconstruct: 5
            instant ctor: 00:00:00
            instant with: 00:00:00
            checked instant ctor: ok 00:00:00
            checked instant offset: ok 00:00:00
            checked instant invalid: refused OutOfRange
            default: ok 0
            parameterless: ok 0
            """.ReplaceLineEndings("\n"),
            (string)run.Invoke(null, null)!);
    }

    [Fact]
    public void ConstrainedAlias_Default_HoldsTheBaseDefaultForEveryBaseType()
    {
        // #974: `default(T)` is the one alias construction that runs no code
        // (§3.3). One alias per built-in name; a name an alias cannot take is
        // listed with the codes that refuse it, so a change either way fails.
        var refused = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var accepted = new List<(string Name, string Spelling)>();
        foreach (var name in SymbolTable.AllBuiltInTypeNames(includeErrorTypes: true)
                     .OrderBy(n => n, StringComparer.Ordinal))
        {
            // A generic built-in takes Integer for each argument it needs.
            var spellings = new[] { name, $"{name}<Integer>", $"{name}<Integer, Integer>" };
            var codes = spellings.Select(BaseRefusals).ToList();
            if (codes.FindIndex(c => c.Length == 0) is var found and >= 0)
                accepted.Add((name, spellings[found]));
            else
                refused[name] = codes[0];
        }

        Assert.Equal(
            """
            CalendarShiftFault | TRULIC2001
            Collation | TRULIC2004
            DaylightSavingFault | TRULIC2001
            """.ReplaceLineEndings("\n"),
            string.Join("\n", refused.Select(r => $"{r.Key} | {r.Value}")));

        var source = "module Test.Defaults\n"
            + string.Concat(accepted.Select(a => $"type Of{a.Name}: {a.Spelling}\n"));
        var assembly = CompileEmitted(EmitModules(source));
        var mismatches = new List<string>();
        foreach (var (name, _) in accepted)
        {
            var alias = assembly.GetType($"Test.Defaults.Of{name}")!;
            var value = alias.GetProperty("Value")!;
            var expected = value.PropertyType.IsValueType ? Activator.CreateInstance(value.PropertyType) : null;
            var actual = value.GetValue(Activator.CreateInstance(alias));
            if (!Equals(expected, actual))
                mismatches.Add($"{name}: {actual ?? "null"}");
        }

        Assert.Empty(mismatches);

        static string BaseRefusals(string spelling) => string.Join(",",
            SemanticAnalyzer.Analyze([TrulicParser.Parse($"module Test.Base\ntype A: {spelling}\n")])
                .Diagnostics
                .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
                .Select(d => d.Code)
                .Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public void AliasCalls_ValidateEveryHopAndReturnTheDeclaredAlias()
    {
        var assembly = LoadAssembly("""
            module Test.AliasCalls

            error QuantityError { NotPositive }
            type Positive: Integer
              check value > 0 rejects QuantityError.NotPositive
            type Quantity: Positive

            pure Make(n: Integer): Quantity
            {
              return Quantity(n)

              verify "constructs" { (4) == 4 }
            }
            """);

        var make = assembly.GetType("Test.AliasCalls.AliasCallsFunctions")!
            .GetMethod("Make", BindingFlags.Public | BindingFlags.Static)!;
        var valid = make.Invoke(null, [4L]);
        var positive = valid!.GetType().GetProperty("Value")!.GetValue(valid)!;
        Assert.Equal(4L, positive.GetType().GetProperty("Value")!.GetValue(positive));

        var invalid = Assert.Throws<TargetInvocationException>(() => make.Invoke(null, [0L]));
        Assert.IsType<AliasValidationException>(invalid.InnerException);
    }

    [Fact]
    public void ImportedAliasCalls_UseEveryVisibleSpelling()
    {
        var assembly = LoadAssembly(
            """
            module Test.AliasLibrary
            type Marker: String
            """,
            """
            module Test.AliasConsumer
            import Test.AliasLibrary as Lib

            pure Bare(): Marker
            {
              return Marker("bare")

              verify "bare" { () == Marker("bare") }
            }
            pure Short(): Marker
            {
              return Lib.Marker("short")

              verify "short" { () == Lib.Marker("short") }
            }
            pure Full(): Marker
            {
              return Test.AliasLibrary.Marker("full")

              verify "full" { () == Test.AliasLibrary.Marker("full") }
            }
            """);

        var functions = assembly.GetType("Test.AliasConsumer.AliasConsumerFunctions")!;
        Assert.Equal("bare", functions.GetMethod("Bare")!.Invoke(null, null)!.ToString());
        Assert.Equal("short", functions.GetMethod("Short")!.Invoke(null, null)!.ToString());
        Assert.Equal("full", functions.GetMethod("Full")!.Invoke(null, null)!.ToString());
    }

    [Fact]
    public void ALocalFunction_OwnsACallSpellingSharedWithALocalAlias()
    {
        var assembly = LoadAssembly("""
            module Test.AliasFunctionCollision
            type Marker: String

            pure Marker(value: String): String
            {
              return "function:" + value

              verify "function" { ("x") == "function:x" }
            }

            pure Use(): String
            {
              return Marker("x")

              verify "call" { () == "function:x" }
            }
            """);

        var use = assembly.GetType(
                "Test.AliasFunctionCollision.AliasFunctionCollisionFunctions")!
            .GetMethod("Use", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal("function:x", use.Invoke(null, null));
    }

    [Fact]
    public void ConstrainedAlias_ComparedToOutOfDomainLiteral_DoesNotThrow()
    {
        // A `Quantity` is `> 0`, so 0 is outside its domain. An ordering guard
        // against the literal 0 (`q > 0`) is lowered to a `.Value` comparison
        // (#371), so it evaluates in the base domain instead of forcing 0
        // through the validating base→alias conversion — which throws, turning
        // an ordinary guard into a runtime crash. Equality against the base is
        // nominally isolated (#374, TRULIC2094): its sanctioned spelling is the
        // explicit unwrap (`q.Value != 0`), which trivially evaluates in the
        // base domain — pinned here end to end.
        var assembly = LoadAssembly("""
            module Test.Alias

            error QtyError { NotPositive }

            type Quantity: Integer
              check value > 0 rejects QtyError.NotPositive

            pure IsNonZero(q: Quantity): Boolean
            {
              return q.Value != 0

              verify "a positive quantity is non-zero" { (5) == true }
            }

            pure ExceedsZero(q: Quantity): Boolean
            {
              return q > 0

              verify "a positive quantity exceeds zero" { (5) == true }
            }
            """);

        var quantityType = assembly.GetType("Test.Alias.Quantity");
        Assert.NotNull(quantityType);
        var fromLong = quantityType!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Explicit"
                && m.ReturnType == quantityType
                && m.GetParameters() is [{ ParameterType: var p }] && p == typeof(long));
        var five = fromLong.Invoke(null, new object[] { 5L });

        var functions = assembly.GetType("Test.Alias.AliasFunctions");
        Assert.NotNull(functions);
        var isNonZero = functions!.GetMethod("IsNonZero", BindingFlags.Public | BindingFlags.Static)!;
        var exceedsZero = functions.GetMethod("ExceedsZero", BindingFlags.Public | BindingFlags.Static)!;
        Assert.True((bool)isNonZero.Invoke(null, new[] { five })!);
        Assert.True((bool)exceedsZero.Invoke(null, new[] { five })!);
    }

    [Fact]
    public void TableOverUnionVariants_ExecutesEveryRow()
    {
        // A `table` column whose input is a union dispatches on bare variant
        // names; the emitter must write them as `Union.Variants.Name` type
        // patterns or the emitted C# does not compile at all. Executing one
        // input per row (plus the wildcard fall-through) proves both the
        // compile and the row-selection semantics.
        var assembly = LoadAssembly("""
            module Test.TableUnion

            union Signal {
              Green
              Amber
              Red
            }

            pure Advice(signal: Signal, urgent: Boolean): String
            {
              return match (signal, urgent) {
                (Green, _) => "go"
                (Amber, true) => "go"
                (_, _) => "stop"
              }

              verify "Advice grid" {
                (Signal.Green, false) == "go"
                (Signal.Amber, true) == "go"
                (Signal.Amber, false) == "stop"
                (Signal.Red, true) == "stop"
              }
            }
            """);

        var signalType = assembly.GetType("Test.TableUnion.Signal");
        Assert.NotNull(signalType);
        object VariantValue(string name) =>
            signalType!.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        var functions = assembly.GetType("Test.TableUnion.TableUnionFunctions");
        Assert.NotNull(functions);
        var advice = functions!.GetMethod("Advice", BindingFlags.Public | BindingFlags.Static)!;

        // Every (variant, urgency) combination maps to its expected row —
        // the full 3x2 domain, not a sample, so a mis-qualified pattern that
        // silently falls through to the wildcard cannot pass.
        Assert.Equal("go", (string)advice.Invoke(null, new[] { VariantValue("Green"), (object)false })!);
        Assert.Equal("go", (string)advice.Invoke(null, new[] { VariantValue("Green"), (object)true })!);
        Assert.Equal("go", (string)advice.Invoke(null, new[] { VariantValue("Amber"), (object)true })!);
        Assert.Equal("stop", (string)advice.Invoke(null, new[] { VariantValue("Amber"), (object)false })!);
        Assert.Equal("stop", (string)advice.Invoke(null, new[] { VariantValue("Red"), (object)false })!);
        Assert.Equal("stop", (string)advice.Invoke(null, new[] { VariantValue("Red"), (object)true })!);
    }

    [Fact]
    public void ShapeCheck_ChoosesItsMessageFromAField()
    {
        const string source = """
            module Test.Clause
            shape S {
              X: Integer
              N: String
              check X > 0 rejects X == 0 ? "zero " + N : "negative"
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        var create = LoadAssembly(source).GetType("Test.Clause.S")!
            .GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, Get(Get(create.Invoke(null, [1L, "n"])!, "Value"), "X"));
        Assert.Equal("zero n", Get(create.Invoke(null, [0L, "n"])!, "Error"));
        Assert.Equal("negative", Get(create.Invoke(null, [-1L, "n"])!, "Error"));
    }

    [Fact]
    public void FunctionCheck_UpdatesRecordInRejectionArgument()
    {
        const string source = """
            module Test.Clause
            shape Amount { Total: Integer }
            error E { Bad(Detail: Amount) }
            pure F(x: Integer): Integer
              rejects E
              check x > 0 rejects E.Bad(Amount { Total: 1 } with { Total: x })
            {
              return x

              verify "values" {
                (1) == 1
                (0) rejects E.Bad
              }
            }
            """;
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics);
        var function = LoadFunction(source, "Test.Clause.ClauseFunctions", "F");
        Assert.Equal(1L, Get(function.Invoke(null, [1L])!, "Value"));
        var error = Get(function.Invoke(null, [-2L])!, "Error");
        Assert.Equal(-2L, Get(Get(error, "Detail"), "Total"));
    }

    /// <summary>
    /// #613: a <c>match</c> whose subject is ERROR-typed must have its arms
    /// qualified exactly like a union subject's, for every declared variant of
    /// an error a transition rejects with. Since #744 the compiler adds no
    /// member to that error, so its domain is what the author declares. Before the
    /// variant-domain index, the qualification map was built from
    /// <c>UnionDecl</c> only, so no spelling of this match emitted compilable
    /// C#: bare arms left as raw identifiers (CS0103), qualified arms rendered
    /// as the static factory value where a type pattern is required.
    /// </summary>
    [Theory]
    [InlineData("bare", """
        Nope => 1
        Late => 2
        Deep(k) => k
        """)]
    [InlineData("qualified", """
        Rej.Nope => 1
        Rej.Late => 2
        Rej.Deep(k) => k
        """)]
    public void MatchOnErrorTypedSubject_BothSpellings_CompileAndExecute(string spelling, string arms)
    {
        Assert.NotNull(spelling); // theory axis label only
        var assembly = LoadAssembly($$"""
            module Test.ErrMatch

            error Rej {
              Nope
              Late
              Deep(Code: Integer)
            }

            union Ev {
              Reset
              Bump
            }

            shape Doc {
              Level: Integer
              State: Ev

              transitions on State {
                Go {
                  Reset => Bump
                    check Level > 0
                      rejects Rej.Nope
                  Bump => Bump
                }

                verify "go" {
                  Go(Doc { Level: 1, State: Ev.Reset }) is { State: Ev.Bump }
                  Go(Doc { Level: 0, State: Ev.Reset }) rejects Rej.Nope
                }
              }
            }

            pure Describe(e: Rej): Integer
            {
              return match e {
                {{arms}}
              };

              verify "a" { (Rej.Nope) == 1 }
              verify "b" { (Rej.Late) == 2 }
              verify "c" { (Rej.Deep(7)) == 7 }
            }
            """);

        var rejType = assembly.GetType("Test.ErrMatch.Rej");
        Assert.NotNull(rejType);
        object Variant(string name) =>
            rejType!.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var deep = rejType!.GetMethod("Deep", BindingFlags.Public | BindingFlags.Static)!;

        var functions = assembly.GetType("Test.ErrMatch.ErrMatchFunctions");
        Assert.NotNull(functions);
        var describe = functions!.GetMethod("Describe", BindingFlags.Public | BindingFlags.Static)!;

        // The full domain (two declared nullary variants and a declared
        // payload variant), each dispatching to its own arm, so a
        // mis-qualified pattern cannot pass by falling through.
        Assert.Equal(1L, (long)describe.Invoke(null, new[] { Variant("Nope") })!);
        Assert.Equal(2L, (long)describe.Invoke(null, new[] { Variant("Late") })!);
        Assert.Equal(7L, (long)describe.Invoke(null, new[] { deep.Invoke(null, new object[] { 7L })! })!);
    }

    /// <summary>
    /// #749: a standalone <c>rounded</c> term compiles through Roslyn and
    /// executes to the runtime helper's value, and a whole grid over a whole
    /// number lands in the integer width its slot declares. An unannotated
    /// <c>let</c> over a rounded term or a <c>/</c> holds the type the checker
    /// infers for it.
    /// </summary>
    [Fact]
    public void StandaloneRounding_CompilesAndExecutes()
    {
        var asm = LoadAssembly("""
            module Test.Round749
            type Count: Integer
            pure Capped(d: Decimal): Rational
            {
              return d rounded HalfEven to 2

              verify "two places, ties to even" { (2.345) == 2.34 }
            }
            pure Percent(share: Decimal): Rational
            {
              return share * 100.0 rounded HalfEven to 1

              verify "rounds the product" { (0.12345) == 12.3 }
            }
            pure Sum(a: Decimal, b: Decimal): Rational
            {
              return (a + b) rounded HalfUp to 2

              verify "rounds the sum" { (1.004, 1.004) == 2.01 }
            }
            pure Term(a: Decimal, b: Decimal): Rational
            {
              return a + (b rounded HalfUp to 2)

              verify "rounds one term" { (1.004, 1.004) == 2.004 }
            }
            pure Whole(d: Decimal): Rational
            {
              return d rounded HalfUp to 0

              verify "nearest whole" { (2.5) == 3 }
            }
            pure Band(n: Integer): Rational
            {
              return n rounded HalfUp by 10

              verify "nearest ten" { (125) == 130 }
            }
            pure BandNegative(n: Integer): Rational
            {
              return n rounded HalfUp by 10

              verify "nearest ten below zero" { (-125) == -130 }
            }
            pure Grid(n: Integer): Rational
            {
              return n rounded HalfUp by 0.3

              verify "a step that does not divide 1" { (1) == 0.9 }
            }
            pure Nickel(price: Decimal): Rational
            {
              return price rounded HalfUp by 0.05

              verify "nearest nickel" { (1.02) == 1.00 }
            }
            pure Share(done: Integer): Rational
            {
              return done / 3 * 100 rounded HalfUp to 1

              verify "a quotient in the chain is a Decimal" { (1) == 33.3 }
            }
            pure Twice(n: Integer): Rational
            {
              return (n rounded HalfUp by 10) rounded HalfUp by 100

              verify "a band of a band" { (123) == 100 }
            }
            pure WholeBand(d: Decimal): Rational
            {
              return (d rounded HalfUp to 0) rounded HalfUp by 10

              verify "whole, then a band" { (123.4) == 120 }
            }
            pure Mixed(n: Integer, k: Integer): Rational
            {
              return n * k rounded HalfUp by 10

              verify "a whole product" { (12, 13) == 160 }
            }
            pure Echo(n: Integer): Integer
            {
              return n

              verify "identity" { (5) == 5 }
            }
            pure AtArgument(n: Integer): Boolean
            {
              return Echo((n rounded HalfUp by 10).toIntegerExact()) == 120

              verify "an Integer argument takes a long" { (123) == true }
            }
            pure InSum(d: Decimal, k: Integer): Boolean
            {
              return Echo((k + (d rounded HalfUp to 0)).toIntegerExact()) == 4

              verify "a whole term in an Integer sum" { (2.5, 1) == true }
            }
            pure DecimalTerm(n: Integer, d: Decimal): Rational
            {
              return n + (d rounded HalfUp to 2)

              verify "a Decimal term makes a Decimal sum" { (1, 2.345) == 3.35 }
            }
            pure LetBand(d: Decimal): Rational
            {
              let m = d rounded HalfUp to 0
              return m rounded HalfUp by 10

              verify "a band over a whole let" { (123.4) == 120 }
            }
            pure LetQuotient(n: Integer): Rational
            {
              let s = n / 4
              return s

              verify "a quotient let is a Decimal" { (1) == 0.25 }
            }
            pure LetSum(n: Integer, d: Decimal): Rational
            {
              let s = n + (d rounded HalfUp to 0)
              return s

              verify "a whole term in a sum let" { (1, 2.5) == 4 }
            }
            pure LetBranch(n: Integer, d: Decimal): Rational
            {
              let m = n > 0 ? n : (d rounded HalfUp to 0)
              return m rounded HalfUp by 10

              verify "branches agree on an Integer" { (0, 123.4) == 120 }
            }
            pure LetArm(o: Option<Integer>, d: Decimal): Rational
            {
              let m = match o { Some(j) => j, None => d rounded HalfUp to 0 }
              return m rounded HalfUp by 10

              verify "an arm's binder beside a whole rounded result" { (None, 123.4) == 120 }
            }
            pure LetAnnotated(d: Decimal): Rational
            {
              let m: Integer = (d rounded HalfUp to 0).toIntegerExact()
              return m

              verify "an annotated let takes the whole result" { (2.5) == 3 }
            }
            pure LetHex(b: Integer): Rational
            {
              let m = b rounded HalfUp by 10
              return m

              verify "a band over a hex argument" { (0x7B) == 120 }
            }
            pure AliasBranch(c: Count, d: Decimal, p: Boolean): Rational
            {
              let x = p ? c : (d rounded HalfUp to 0)
              return x

              verify "an alias beside a whole rounded result" { (Count(5), 2.5, false) == 3 }
            }
            pure AliasBranchEquals(c: Count, d: Decimal, p: Boolean): Boolean
            {
              return (p ? c : (d rounded HalfUp to 0)) == 3

              verify "joined with no slot" { (Count(5), 2.5, false) == true }
            }
            pure Size(xs: List<Rational>): Integer
            {
              return xs.Length

              verify "v" { ([1, 2]) == 2 }
            }
            pure Thin(x: Integer): Integer
            {
              return x

              verify "v" { (4) == 4 }
            }
            pure ListInInteger(d: Decimal, xs: List<Decimal>): Rational
            {
              let ys = [d rounded HalfUp to 0]
              return Size(ys) + Size(xs.map(x => x rounded HalfUp to 0)) > 1 ? 2 : 0

              verify "a list of whole results is a List<Integer>" { (2.5, [1.5]) == 2 }
            }
            pure FoldAtArgument(xs: List<Decimal>): Rational
            {
              return Thin(xs.fold(0, (acc, x) => acc + (x rounded HalfUp to 0).toIntegerExact())) * 1.5

              verify "the step accumulates at the argument's type" { ([2.5, 1.2]) == 6.0 }
            }
            pure ReduceAtElement(ks: List<Integer>): Rational
            {
              return Thin(ks.reduce((acc, k) => acc + (k rounded HalfUp by 10).toIntegerExact())) * 1.5

              verify "the step accumulates at the element's type" { ([12, 3]) == 18.0 }
            }
            """);
        var t = asm.GetType("Test.Round749.Round749Functions")!;
        object Call(string name, params object[] args) => t.GetMethod(name)!.Invoke(null, args)!;

        Assert.Equal(Rational.ParseExact("2.34"), (Rational)Call("Capped", 2.345m));
        Assert.Equal(Rational.ParseExact("12.3"), (Rational)Call("Percent", 0.12345m));
        Assert.Equal(Rational.ParseExact("2.01"), (Rational)Call("Sum", 1.004m, 1.004m));
        Assert.Equal(Rational.ParseExact("2.004"), (Rational)Call("Term", 1.004m, 1.004m));
        Assert.Equal(Rational.ParseExact("3"), (Rational)Call("Whole", 2.5m));
        Assert.Equal(Rational.ParseExact("130"), (Rational)Call("Band", 125L));
        Assert.Equal(Rational.ParseExact("-130"), (Rational)Call("BandNegative", -125L));
        Assert.Equal(typeof(Rational), t.GetMethod("BandNegative")!.ReturnType);
        Assert.Equal(Rational.ParseExact("0.9"), (Rational)Call("Grid", 1L));
        Assert.Equal(Rational.ParseExact("1.00"), (Rational)Call("Nickel", 1.02m));
        Assert.Equal(Rational.ParseExact("33.3"), (Rational)Call("Share", 1L));
        Assert.Equal(Rational.ParseExact("100"), (Rational)Call("Twice", 123L));
        Assert.Equal(Rational.ParseExact("120"), (Rational)Call("WholeBand", 123.4m));
        Assert.Equal(Rational.ParseExact("160"), (Rational)Call("Mixed", 12L, 13L));
        Assert.True((bool)Call("AtArgument", 123L));
        Assert.True((bool)Call("InSum", 2.5m, 1L));
        Assert.Equal(Rational.ParseExact("3.35"), (Rational)Call("DecimalTerm", 1L, 2.345m));
        Assert.Equal(Rational.ParseExact("120"), (Rational)Call("LetBand", 123.4m));
        Assert.Equal(Rational.ParseExact("0.25"), (Rational)Call("LetQuotient", 1L));
        Assert.Equal(Rational.ParseExact("4"), (Rational)Call("LetSum", 1L, 2.5m));
        Assert.Equal(Rational.ParseExact("120"), (Rational)Call("LetBranch", 0L, 123.4m));
        Assert.Equal(Rational.ParseExact("130"), (Rational)Call("LetBranch", 125L, 0m));
        Assert.Equal(Rational.ParseExact("130"), (Rational)Call("LetArm", Option.Some(125L), 0m));
        Assert.Equal(Rational.ParseExact("120"), (Rational)Call("LetArm", Option.None<long>(), 123.4m));
        Assert.Equal(Rational.ParseExact("3"), (Rational)Call("LetAnnotated", 2.5m));
        Assert.Equal(Rational.ParseExact("120"), (Rational)Call("LetHex", 123L));
        // An alias and a whole rounded result join at `Integer`, where the
        // host refused `Count` beside `long` (CS0172).
        var countType = asm.GetType("Test.Round749.Count")!;
        var count = countType.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "op_Explicit" && m.ReturnType == countType)
            .Invoke(null, [5L])!;
        Assert.Equal(Rational.ParseExact("5"), (Rational)Call("AliasBranch", count, 2.5m, true));
        Assert.Equal(Rational.ParseExact("3"), (Rational)Call("AliasBranch", count, 2.5m, false));
        Assert.True((bool)Call("AliasBranchEquals", count, 2.5m, false));
        Assert.False((bool)Call("AliasBranchEquals", count, 2.5m, true));
        // A whole rounded result takes the type of the slot it fills: the list
        // and the callback result are `List<Integer>`, and a step takes its
        // accumulator's type.
        Assert.Equal(Rational.ParseExact("2"), (Rational)Call("ListInInteger", 2.5m, TrulicList.Of(1.5m)));
        Assert.Equal(Rational.ParseExact("6.0"), (Rational)Call("FoldAtArgument", TrulicList.Of(2.5m, 1.2m)));
        Assert.Equal(Rational.ParseExact("18.0"), (Rational)Call("ReduceAtElement", TrulicList.Of(12L, 3L)));
    }

    /// <summary>
    /// #531: <c>Integer / Integer</c> narrowed to an <c>Integer</c> return via the
    /// explicit <c>rounded Floor to 0</c> conversion compiles through Roslyn and
    /// executes to the truncating-toward-negative-infinity result — the shape that
    /// replaces the refused implicit narrowing.
    /// </summary>
    [Fact]
    public void IntegerDivision_ExplicitRoundedToZero_CompilesAndExecutes()
    {
        var half = LoadFunction("""
            module Test.Div531
            pure Half(a: Integer): Integer
            {
              return (a / 2 rounded Floor to 0).toIntegerExact()

              verify "halves toward negative infinity" { (6) == 3 }
            }
            """, "Test.Div531.Div531Functions", "Half");

        Assert.Equal(3L, (long)half.Invoke(null, new object[] { 6L })!);
        Assert.Equal(3L, (long)half.Invoke(null, new object[] { 7L })!);
        Assert.Equal(-4L, (long)half.Invoke(null, new object[] { -7L })!);
    }

    /// <summary>
    /// #531: the narrowing is refused in the analyzer (TRULIC2076), so an implicit
    /// <c>Integer / Integer</c> narrowed to <c>Integer</c> never reaches codegen —
    /// so the uncompilable <c>decimal</c> → <c>long</c> return is never emitted.
    /// </summary>
    [Fact]
    public void IntegerDivision_WithoutExplicitRounding_IsRefusedBeforeCodegen()
    {
        var module = TrulicParser.Parse("""
            module Test.Div531Bad
            pure Div(a: Integer): Integer
            {
              return a / 2

              verify "would halve" { (6) == 3 }
            }
            """);

        var errors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();

        Assert.Contains(errors, d =>
            d.Code == Diagnostics.DiagnosticCodes.DivisionResultRequiresExactConversion);
    }

    /// <summary>
    /// #531 non-regression: division whose result is <c>Rational</c> —
    /// <c>Integer / Integer</c> (2.5), <c>Integer / Decimal</c>, and
    /// <c>Decimal / Decimal</c> — still emits valid, executing code. A bounded result
    /// requires an explicit exact conversion.
    /// </summary>
    [Fact]
    public void Division_RationalResults_CompileAndExecute()
    {
        var asm = LoadAssembly("""
            module Test.DivMix
            pure IntRatio(a: Integer): Rational
            {
              return a / 2

              verify "5/2 = 2.5" { (5) == 2.5 }
            }
            pure IntByDecimal(a: Integer): Rational
            {
              return a / 4.0

              verify "1/4.0 = 0.25" { (1) == 0.25 }
            }
            pure DecByDecimal(a: Decimal): Rational
            {
              return a / 4.0

              verify "1.0/4.0 = 0.25" { (1.0) == 0.25 }
            }
            """);
        var t = asm.GetType("Test.DivMix.DivMixFunctions")!;

        Assert.Equal(Rational.ParseExact("2.5"), (Rational)t.GetMethod("IntRatio")!.Invoke(null, new object[] { 5L })!);
        Assert.Equal(Rational.ParseExact("0.25"), (Rational)t.GetMethod("IntByDecimal")!.Invoke(null, new object[] { 1L })!);
        Assert.Equal(Rational.ParseExact("0.25"), (Rational)t.GetMethod("DecByDecimal")!.Invoke(null, new object[] { 1.0m })!);
    }

    /// <summary>
    /// #531 completeness (call-argument landing site): a division narrowed to an
    /// integer parameter is refused before codegen (TRULIC2076), and the explicit
    /// `rounded Floor to 0` form compiles through Roslyn and executes.
    /// </summary>
    [Fact]
    public void IntegerCallArgumentDivision_ImplicitRefused_ExplicitCompilesAndExecutes()
    {
        var implicitErrors = SemanticAnalyzer.Analyze([TrulicParser.Parse("""
            module Test.Arg531
            pure Sink(n: Integer): Integer
            {
              return n

              verify "identity" { (3) == 3 }
            }
            pure Caller(a: Integer): Integer
            {
              return Sink(a / 2)

              verify "halves via sink" { (6) == 3 }
            }
            """)]).Diagnostics.Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error).ToList();
        Assert.Contains(implicitErrors, d =>
            d.Code == Diagnostics.DiagnosticCodes.DivisionResultRequiresExactConversion);

        var caller = LoadFunction("""
            module Test.Arg531
            pure Sink(n: Integer): Integer
            {
              return n

              verify "identity" { (3) == 3 }
            }
            pure Caller(a: Integer): Integer
            {
              return Sink((a / 2 rounded Floor to 0).toIntegerExact())

              verify "halves via sink" { (6) == 3 }
            }
            """, "Test.Arg531.Arg531Functions", "Caller");
        Assert.Equal(3L, (long)caller.Invoke(null, new object[] { 6L })!);
    }

    [Fact]
    public void NfdIdentifierReference_RoundTrips_ThroughEmittedCSharp()
    {
        // #579: identifiers are NFC-normalized at lex time, so the NFD
        // reference below binds the NFC declaration and the emitted C# carries
        // ONE canonical (NFC) spelling. Roslyn does not normalize identifiers
        // (NFC and NFD spellings are distinct C# symbols), so emitting mixed
        // forms would fail to compile with CS0103.
        var module = TrulicParser.Parse(
            "module Test.Nfc\n"
            + "pure Caf\u00e9(x: Integer): Integer\n"
            + "{ return x + 1;\n"
            + "  verify \"adds one\" { (1) == 2 }\n}\n"
            + "pure Use(x: Integer): Integer\n"
            + "{ return Cafe\u0301(x);\n"
            + "  verify \"delegates\" { (1) == 2 }\n}\n");

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var emittedText = string.Concat(emitted.Select(e => e.SourceText));
        // Ordinal comparison: the culture-sensitive default treats NFC and NFD
        // as equal, which is exactly the distinction being pinned here.
        Assert.Contains("Caf\u00e9", emittedText, StringComparison.Ordinal);
        Assert.DoesNotContain("Cafe\u0301", emittedText, StringComparison.Ordinal);

        var assembly = CompileEmitted(emitted);
        var functionsType = assembly.GetType("Test.Nfc.NfcFunctions");
        Assert.NotNull(functionsType);

        // The CLR member name is the NFC spelling.
        var cafe = functionsType!.GetMethod("Caf\u00e9", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(cafe);

        var use = functionsType.GetMethod("Use", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(use);
        Assert.Equal(6L, (long)use!.Invoke(null, new object[] { 5L })!);
    }

    [Fact]
    public void NfdIdentifierDeclaration_EmitsNfcCSharpIdentifier()
    {
        // Mirror direction: declared NFD, referenced NFC. The emitted C#
        // identifier — and hence the CLR member name host code or an extern
        // impl binds to — is still the canonical NFC form.
        var module = TrulicParser.Parse(
            "module Test.Nfc2\n"
            + "pure Cafe\u0301(x: Integer): Integer\n"
            + "{ return x + 1;\n"
            + "  verify \"adds one\" { (1) == 2 }\n}\n"
            + "pure Use(x: Integer): Integer\n"
            + "{ return Caf\u00e9(x);\n"
            + "  verify \"delegates\" { (1) == 2 }\n}\n");

        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = CSharpEmitter.Emit(module).ToList();
        var emittedText = string.Concat(emitted.Select(e => e.SourceText));
        // Ordinal — see above: the culture-sensitive default would find the
        // NFD needle inside the (correct) NFC output.
        Assert.DoesNotContain("Cafe\u0301", emittedText, StringComparison.Ordinal);

        var assembly = CompileEmitted(emitted);
        var functionsType = assembly.GetType("Test.Nfc2.Nfc2Functions");
        Assert.NotNull(functionsType);
        var cafe = functionsType!.GetMethod("Caf\u00e9", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(cafe);
        Assert.Equal(2L, (long)cafe!.Invoke(null, new object[] { 1L })!);
    }

    /// <summary>
    /// #602: a Boolean subject covered by unguarded <c>true</c> and
    /// <c>false</c> arms exhausts the emitted C# switch, so the emitter drops
    /// both the fallback and any later arm. Compiling is only half the claim —
    /// the arms that survive must still compute what the source says, and a
    /// dropped arm must be one that could never have fired. Both directions are
    /// asserted on VALUES, over the whole input domain (a Boolean has two
    /// members, so this is exhaustive, not a sample).
    /// </summary>
    [Fact]
    public void BooleanPairMatch_ExecutesEveryArm_AndTheDeadGuardedArmNeverFires()
    {
        var assembly = LoadProject("""
            module Test.BoolExhaustive

            pure Pick(n: Boolean): Integer
            {
              return match n {
                true => 1
                false => 2
              }

              verify "both literals" {
                (true) == 1
                (false) == 2
              }
            }

            pure PickGuardedExtra(n: Boolean, p: Boolean): Integer
            {
              return match n {
                true => 1
                false => 2
                _ when p => 3
              }

              verify "the guarded arm is dead" {
                (true, false) == 1
                (false, true) == 2
              }
            }

            pure Route(n: Boolean): Integer
            {
              match n {
                true => { return 1 }
                false => { return 2 }
              }

              verify "statement-shaped pair" {
                (true) == 1
                (false) == 2
              }
            }
            """);

        var functions = assembly.GetType("Test.BoolExhaustive.BoolExhaustiveFunctions");
        Assert.NotNull(functions);
        var pick = functions!.GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;
        var guarded = functions.GetMethod("PickGuardedExtra", BindingFlags.Public | BindingFlags.Static)!;
        var route = functions.GetMethod("Route", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(1L, (long)pick.Invoke(null, [true])!);
        Assert.Equal(2L, (long)pick.Invoke(null, [false])!);

        // The whole 2x2 domain: the dropped `_ when p` arm's body (3) must be
        // unreachable for EVERY input, including the two where its guard holds.
        Assert.Equal(1L, (long)guarded.Invoke(null, [true, true])!);
        Assert.Equal(1L, (long)guarded.Invoke(null, [true, false])!);
        Assert.Equal(2L, (long)guarded.Invoke(null, [false, true])!);
        Assert.Equal(2L, (long)guarded.Invoke(null, [false, false])!);

        Assert.Equal(1L, (long)route.Invoke(null, [true])!);
        Assert.Equal(2L, (long)route.Invoke(null, [false])!);
    }

    /// <summary>
    /// The silence twin of the test above: one literal covers half a Boolean, so
    /// the fallback is REACHABLE and must still be emitted. Asserted by
    /// executing the uncovered input and demanding the defined host exception
    /// — a fallback that had been dropped would compile (with a warning) and
    /// throw <c>SwitchExpressionException</c> instead.
    /// </summary>
    [Fact]
    public void SingleLiteralMatch_KeepsTheFallback_AndThrowsOnTheUncoveredValue()
    {
        var assembly = LoadProject("""
            module Test.BoolPartial

            pure Pick(n: Boolean): Integer
            {
              return match n {
                true => 1
              }

              verify "single literal" {
                (true) == 1
              }
            }
            """);

        var pick = assembly.GetType("Test.BoolPartial.BoolPartialFunctions")!
            .GetMethod("Pick", BindingFlags.Public | BindingFlags.Static)!;

        Assert.Equal(1L, (long)pick.Invoke(null, [true])!);
        var thrown = Assert.Throws<TargetInvocationException>(() => pick.Invoke(null, [false]));
        var inner = Assert.IsType<InvalidOperationException>(thrown.InnerException);
        Assert.Equal("Non-exhaustive match", inner.Message);
    }

    [Fact]
    public void MatchSubject_ExecutesOverPlainBooleanAndAnAlias()
    {
        var assembly = LoadProject("""
            module Test.CallSubject

            type Flag: Boolean

            pure Positive(n: Integer): Boolean
            {
              return n > 0

              verify "smoke" {
                (1) == true
                (0) == false
              }
            }

            pure Flagged(n: Integer): Flag
            {
              return n > 0

              verify "smoke" {
                (1) == true
                (0) == false
              }
            }

            pure Direct(n: Integer): Integer
            {
              return match Positive(n) {
                true => 1
                false => 2
              }

              verify "direct spelling" {
                (1) == 1
                (0) == 2
              }
            }


            pure DirectAlias(n: Integer): Integer
            {
              return match Flagged(n) {
                true => 1
                false => 2
              }

              verify "direct spelling over an alias" {
                (1) == 1
                (0) == 2
              }
            }

            """);

        var functions = assembly.GetType("Test.CallSubject.CallSubjectFunctions");
        Assert.NotNull(functions);

        static object Call(Type t, string name, long arg) =>
            t.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [arg])!;

        foreach (var n in new long[] { 1, 0, -1 })
        {
            var expected = n > 0 ? 1L : 2L;
            Assert.Equal(expected, (long)Call(functions!, "Direct", n));
            Assert.Equal(expected, (long)Call(functions!, "DirectAlias", n));
        }
    }

    /// <summary>
    /// #628: a transition on a GENERIC host runs. The entry method is emitted
    /// generic over the declaring type's parameters, so both the accepting and
    /// the rejecting arm are exercised over a closed <c>Crate&lt;long,
    /// string&gt;</c> — a signature that merely compiles could still route
    /// every call to the fallback arm.
    /// </summary>
    [Fact]
    public void TransitionOnAGenericHost_CompilesAndExecutes()
    {
        var assembly = LoadAssembly("""
            module Test.GenTx

            union DoorState {
              Open
              Shut
            }

            error DoorError {
              Blocked
            }

            entity Crate<K, V> {
              Id: String
              Key: K
              Val: V
              Status: DoorState

              transitions on Status {
                verify "close" {
                  Close(Crate<Integer, String> { Id: "c1", Key: 7, Val: "v", Status: DoorState.Open }, 1)
                    is { Status: DoorState.Shut }
                  Close(Crate<Integer, String> { Id: "c1", Key: 7, Val: "v", Status: DoorState.Open }, -1)
                    rejects DoorError.Blocked
                }

                Close(limit: Integer) {
                  Open => Shut
                    check limit >= 0 rejects DoorError.Blocked
                }
              }
            }
            """);

        var crateType = assembly.GetType("Test.GenTx.Crate`2")!.MakeGenericType(typeof(long), typeof(string));
        var stateType = assembly.GetType("Test.GenTx.DoorState")!;
        object State(string name) =>
            stateType.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        var transitions = assembly.GetType("Test.GenTx.CrateTransitions");
        Assert.NotNull(transitions);
        var close = transitions!.GetMethod("Close", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(close);
        // The entry is emitted as a generic METHOD, so the declaring type's
        // parameters are bound per call and every existing `{Name}Transitions.
        // {Entry}(…)` call site (the verification manifest's included) keeps
        // inferring them.
        Assert.Equal(2, close!.GetGenericArguments().Length);
        var closed = close.MakeGenericMethod(typeof(long), typeof(string));

        object Crate(string status)
        {
            var res = typeof(DomainRestorer).GetMethod(nameof(DomainRestorer.Restore))!
                .MakeGenericMethod(crateType)
                .Invoke(new DomainRestorer(), [new Dictionary<string, object?>
                {
                    ["Id"] = "c1",
                    ["Key"] = 7L,
                    ["Val"] = "v",
                    ["Status"] = State(status),
                }])!;
            return res.GetType().GetProperty("Value")!.GetValue(res)!;
        }

        object Close(object crate, long limit) => closed.Invoke(null, [crate, limit])!;

        static bool IsError(object result) =>
            (bool)result.GetType().GetProperty("IsError")!.GetValue(result)!;
        static object Payload(object result, string member) =>
            result.GetType().GetProperty(member)!.GetValue(result)!;

        var accepted = Close(Crate("Open"), 1);
        Assert.False(IsError(accepted));
        var next = Payload(accepted, "Value");
        Assert.Equal(State("Shut"), next.GetType().GetProperty("Status")!.GetValue(next));
        Assert.Equal(7L, next.GetType().GetProperty("Key")!.GetValue(next));

        var rejected = Close(Crate("Open"), -1);
        Assert.True(IsError(rejected));
        Assert.Equal(
            assembly.GetType("Test.GenTx.DoorError")!
                .GetField("Blocked", BindingFlags.Public | BindingFlags.Static)!.GetValue(null),
            Payload(Payload(rejected, "Error"), "RejectedError"));

        // The state that has no arrow is refused with the block's own
        // NotAllowed(State, Command) (#744); DoorError gains no member.
        var stuck = Close(Crate("Shut"), 1);
        Assert.True(IsError(stuck));
        var refusal = Payload(stuck, "Error");
        Assert.True((bool)Payload(refusal, "IsNotAllowed"));
        Assert.Equal("NotAllowed(Shut, Close)", refusal.ToString());
    }

    /// <summary>
    /// #628: an entry parameter spelled like a type parameter, and two more
    /// parameters typed by the declaring type's parameters. A value name
    /// starts lowercase (#1241, D16), so the parameter is <c>k</c> and claims
    /// nothing from <c>K</c> (the PascalCase spelling is TRULIC2165).
    /// Compilation alone cannot show that every parameter type kept its
    /// POSITION in the emitted generic method, so both typed values are
    /// carried through and read back off the result.
    /// </summary>
    [Fact]
    public void TransitionEntryParamSpelledLikeATypeParam_CarriesTheTypedValues()
    {
        var assembly = LoadAssembly("""
            module Test.GenTxClaim

            union DoorState {
              Open
              Shut
            }

            error DoorError {
              Blocked
            }

            entity Crate<K, V> {
              Id: String
              Key: K
              Val: V
              Status: DoorState

              transitions on Status {
                verify "close" {
                  Close(Crate<Integer, String> { Id: "c1", Key: 7, Val: "v", Status: DoorState.Open }, 1, 9, "w")
                    is { Status: DoorState.Shut }
                  Close(Crate<Integer, String> { Id: "c1", Key: 7, Val: "v", Status: DoorState.Open }, -1, 9, "w")
                    rejects DoorError.Blocked
                }

                Close(k: Integer, key: K, val: V) {
                  Open => Shut
                    check k >= 0 rejects DoorError.Blocked
                    with { Key: key, Val: val }
                }
              }
            }
            """);

        var crateType = assembly.GetType("Test.GenTxClaim.Crate`2")!
            .MakeGenericType(typeof(long), typeof(string));
        var stateType = assembly.GetType("Test.GenTxClaim.DoorState")!;
        object State(string name) =>
            stateType.GetField(name, BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        var close = assembly.GetType("Test.GenTxClaim.CrateTransitions")!
            .GetMethod("Close", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(2, close.GetGenericArguments().Length);
        var closed = close.MakeGenericMethod(typeof(long), typeof(string));

        var openRes = typeof(DomainRestorer).GetMethod(nameof(DomainRestorer.Restore))!
            .MakeGenericMethod(crateType)
            .Invoke(new DomainRestorer(), [new Dictionary<string, object?>
            {
                ["Id"] = "c1",
                ["Key"] = 7L,
                ["Val"] = "v",
                ["Status"] = State("Open"),
            }])!;
        var open = openRes.GetType().GetProperty("Value")!.GetValue(openRes)!;
        var accepted = closed.Invoke(null, [open, 1L, 9L, "w"])!;

        Assert.False((bool)accepted.GetType().GetProperty("IsError")!.GetValue(accepted)!);
        var next = accepted.GetType().GetProperty("Value")!.GetValue(accepted)!;
        Assert.Equal(State("Shut"), next.GetType().GetProperty("Status")!.GetValue(next));
        Assert.Equal(9L, next.GetType().GetProperty("Key")!.GetValue(next));
        Assert.Equal("w", next.GetType().GetProperty("Val")!.GetValue(next));

        var rejected = closed.Invoke(null, [open, -1L, 9L, "w"])!;
        Assert.True((bool)rejected.GetType().GetProperty("IsError")!.GetValue(rejected)!);
    }

    /// <summary>
    /// Emits through <see cref="CodeGenPipeline.EmitProject"/> — the path
    /// production compiles, domain code AND verification manifests — so a
    /// manifest-only emission defect cannot pass by being invisible to a
    /// per-declaration emit.
    /// </summary>
    private static Assembly LoadProject(string source)
    {
        var module = TrulicParser.Parse(source);
        var analysisErrors = SemanticAnalyzer.Analyze([module]).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        return CompileEmitted(
            CodeGenPipeline.EmitProject([module], ["Module.trulic"], config: null).ToList());
    }

    /// <summary>
    /// #979: the divisor rule accepts `d != 0.0 &amp;&amp; a / d &gt; 1.0`
    /// because the HOST does not evaluate the right operand when the left one
    /// is false. That is a run-time property, so a test that compiles the
    /// emitted C# does not see it: a lowering that hoisted the right operand
    /// into a local before the operator would compile, and `Safe(4.0, 0.0)`
    /// would throw `DivideByZeroException` outside the Result contract. This
    /// is the one place a band-2 error was demoted to silence on the strength
    /// of a run-time property, so it runs both rows.
    /// </summary>
    [Fact]
    public void AShortCircuitGuardedDivision_DoesNotRunItsDivisionOnTheZeroRow()
    {
        var assembly = LoadAssembly("""
            module Test.Short

            pure Safe(a: Decimal, d: Decimal): Boolean
            {
              return d != 0.0 && a / d > 1.0

              verify "guarded" { (4.0, 2.0) == true }
              verify "zero" { (4.0, 0.0) == false }
            }

            pure SafeOr(a: Decimal, d: Decimal): Boolean
            {
              return d == 0.0 || a / d > 1.0

              verify "guarded" { (4.0, 2.0) == true }
              verify "zero" { (4.0, 0.0) == true }
            }
            """);

        var functions = assembly.GetType("Test.Short.ShortFunctions");
        Assert.NotNull(functions);

        var safe = functions!.GetMethod("Safe", BindingFlags.Public | BindingFlags.Static);
        var safeOr = functions.GetMethod("SafeOr", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(safe);
        Assert.NotNull(safeOr);

        // The guarded row runs the division and answers.
        Assert.Equal(true, safe!.Invoke(null, new object[] { 4.0m, 2.0m }));
        Assert.Equal(true, safeOr!.Invoke(null, new object[] { 4.0m, 2.0m }));

        // The zero row must ANSWER, not throw. A throw here is the guarantee
        // breaking, and it is invisible to a compile-only test.
        Assert.Equal(false, safe.Invoke(null, new object[] { 4.0m, 0.0m }));
        Assert.Equal(true, safeOr.Invoke(null, new object[] { 4.0m, 0.0m }));
    }

    [Fact]
    public void EmittedAliasOverShapeDeclaringValueField_CompilesAndExecutesModCalls()
    {
        var assembly = LoadAssembly("""
            module Test.AliasDeclaredValueEmit

            error BoxError { Bad }

            shape Payload { Amount: Integer }
            shape Box { Value: Integer, Amount: Integer }
            type Quantity: Box

            shape OuterSingleHop {
              Q: Quantity
              check Q.Value.mod(3) == 0 && Q.Amount.mod(2) == 1 rejects BoxError.Bad
            }

            shape DeepBox { Value: Payload, Amount: Integer }
            type DeepOnce: DeepBox
            type DeepTwice: DeepOnce

            shape OuterTwoHop {
              Q: DeepTwice
              check Q.Value.Amount.mod(3) == 0 && Q.Amount == 1 rejects BoxError.Bad
            }

            pure CheckSingleHop(v: Integer, a: Integer): Boolean
              rejects BoxError
            {
              let box = OuterSingleHop { Q: Quantity(Box { Value: v, Amount: a }) }
              return box.Q.Value.mod(3) == 0

              verify "aligned passes" {
                (6, 5) == true
                (5, 5) rejects BoxError.Bad
              }
            }
            """);

        Assert.NotNull(assembly.GetType("Test.AliasDeclaredValueEmit.OuterSingleHop"));
        Assert.NotNull(assembly.GetType("Test.AliasDeclaredValueEmit.OuterTwoHop"));
        var fn = assembly.GetType("Test.AliasDeclaredValueEmit.AliasDeclaredValueEmitFunctions")!
            .GetMethod("CheckSingleHop", BindingFlags.Public | BindingFlags.Static)!;
        var ok = fn.Invoke(null, [6L, 5L])!;
        Assert.Equal(true, ok.GetType().GetProperty("IsOk")!.GetValue(ok));
        Assert.Equal(true, ok.GetType().GetProperty("Value")!.GetValue(ok));
        var badValue = fn.Invoke(null, [5L, 5L])!;
        Assert.Equal(false, badValue.GetType().GetProperty("IsOk")!.GetValue(badValue));
        var badAmount = fn.Invoke(null, [6L, 4L])!;
        Assert.Equal(false, badAmount.GetType().GetProperty("IsOk")!.GetValue(badAmount));
    }

    [Fact]
    public void EmittedQualifiedBuiltInPrefixSegments_EmitAndRunForModCalls()
    {
        var assembly = LoadAssembly("""
            module Test.QualifiedPrefixMod

            error E { Bad }

            type Tag: String
            type Items1: List<Integer>
            type Items2: Items1

            shape OddName {
              Name: String
              check Name.Length.mod(2) == 1 rejects E.Bad
            }

            shape EvenTag {
              Name: Tag
              check Name.Length.mod(2) == 0 rejects E.Bad
            }

            shape Inner {
              Items: Items2
            }

            shape OuterItems {
              Inner: Inner
              check Inner.Items.Length.mod(2) == 0 rejects E.Bad
            }

            pure MakeOddName(s: String): Boolean
              rejects E
            {
              let x = OddName { Name: s }
              return x.Name.Length.mod(2) == 1

              verify "bmp and non-bmp" {
                ("a") == true
                ("ab") rejects E.Bad
              }
            }

            pure MakeEvenTag(s: String): Boolean
              rejects E
            {
              let x = EvenTag { Name: Tag(s) }
              return x.Name.Length.mod(2) == 0

              verify "even tag" {
                ("ab") == true
                ("a") rejects E.Bad
              }
            }

            pure MakeOuterItems(xs: List<Integer>): Boolean
              rejects E
            {
              let x = OuterItems { Inner: Inner { Items: Items2(Items1(xs)) } }
              return x.Inner.Items.Length.mod(2) == 0

              verify "even list" {
                ([1, 2]) == true
                ([1]) rejects E.Bad
              }
            }
            """);

        var functions = assembly.GetType("Test.QualifiedPrefixMod.QualifiedPrefixModFunctions")!;

        // Non-BMP emoji is 1 Unicode scalar (code point), NOT 2 UTF-16 code units.
        var makeOddName = functions.GetMethod("MakeOddName", BindingFlags.Public | BindingFlags.Static)!;
        var emoji = makeOddName.Invoke(null, ["😀"])!;
        Assert.Equal(true, emoji.GetType().GetProperty("IsOk")!.GetValue(emoji));
        Assert.Equal(true, emoji.GetType().GetProperty("Value")!.GetValue(emoji));
        var twoAscii = makeOddName.Invoke(null, ["ab"])!;
        Assert.Equal(false, twoAscii.GetType().GetProperty("IsOk")!.GetValue(twoAscii));

        var makeEvenTag = functions.GetMethod("MakeEvenTag", BindingFlags.Public | BindingFlags.Static)!;
        var evenTagOk = makeEvenTag.Invoke(null, ["ab"])!;
        Assert.Equal(true, evenTagOk.GetType().GetProperty("IsOk")!.GetValue(evenTagOk));
        Assert.Equal(true, evenTagOk.GetType().GetProperty("Value")!.GetValue(evenTagOk));
        var evenTagEmoji = makeEvenTag.Invoke(null, ["😀"])!;
        Assert.Equal(false, evenTagEmoji.GetType().GetProperty("IsOk")!.GetValue(evenTagEmoji));

        var makeOuterItems = functions.GetMethod("MakeOuterItems", BindingFlags.Public | BindingFlags.Static)!;
        var itemsOk = makeOuterItems.Invoke(null, [Trulic.Runtime.TrulicList.Of(1L, 2L)])!;
        Assert.Equal(true, itemsOk.GetType().GetProperty("IsOk")!.GetValue(itemsOk));
        Assert.Equal(true, itemsOk.GetType().GetProperty("Value")!.GetValue(itemsOk));
        var itemsOdd = makeOuterItems.Invoke(null, [Trulic.Runtime.TrulicList.Of(1L)])!;
        Assert.Equal(false, itemsOdd.GetType().GetProperty("IsOk")!.GetValue(itemsOdd));
    }

    [Fact]
    public void IntegerTableAndMatchPatterns_ExecuteDirectLongAndExactMixedNumericComparisons()
    {
        var assembly = LoadAssembly("""
            module Test.IntegerPatternExec

            type Band: Integer check value >= 1 rejects Bad("band")

            union Box {
              Wide(W: Integer)
              Empty
            }

            pure ClassifyTable(band: Integer, code: String): Integer
            {
              return match (band, code) {
                (1, _)                     => 10
                (2, "KEEP")                => 20
                (-9223372036854775808, _)  => 30
                (-0xFF, _)                 => 40
                (>= 100, _)                => 50
                (_, _)                     => 0
              }

              verify "classifies bands" {
                (1, "ANY") == 10
              }
            }

            pure ClassifyOptionBand(opt: Option<Band>): Integer
            {
              return match opt {
                Some(1)    => 1
                Some(>= 5) => 2
                Some(_)    => 3
                None       => 0
              }

              verify "classifies option band" {
                (None) == 0
              }
            }

            pure ClassifyBox(b: Box): Integer
            {
              return match b {
                Wide { W: _ > 10 } => 1
                Wide { W: -1 }     => 2
                _                  => 0
              }

              verify "classifies box" {
                (Box.Empty) == 0
              }
            }

            pure MixedTable(band: Integer, rate: Decimal): Integer
            {
              return match (band, rate) {
                (1, >= 0.5) => 1
                (2, 1)      => 2
                (_, _)      => 0
              }

              verify "classifies mixed table" {
                (1, 0.5) == 1
              }
            }

            pure PreciseDecimal(d: Decimal): Integer
            {
              return match d {
                > 0.1234567890123456789012345678 => 1
                _ => 0
              }

              verify "classifies decimal" {
                (0.5) == 1
              }
            }

            pure ExactRational(r: Rational): Integer
            {
              return match r {
                1 / 3 => 1
                > 0.123456789012345678901234567891 => 2
                _ => 0
              }

              verify "classifies rational" {
                (0.5) == 2
              }
            }
            """);

        var functions = assembly.GetType("Test.IntegerPatternExec.IntegerPatternExecFunctions")!;
        var classifyTable = functions.GetMethod("ClassifyTable", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(10L, classifyTable.Invoke(null, [1L, "ANY"]));
        Assert.Equal(20L, classifyTable.Invoke(null, [2L, "KEEP"]));
        Assert.Equal(0L, classifyTable.Invoke(null, [2L, "OTHER"]));
        Assert.Equal(30L, classifyTable.Invoke(null, [long.MinValue, ""]));
        Assert.Equal(40L, classifyTable.Invoke(null, [-255L, ""]));
        Assert.Equal(50L, classifyTable.Invoke(null, [100L, ""]));
        Assert.Equal(50L, classifyTable.Invoke(null, [long.MaxValue, ""]));
        Assert.Equal(0L, classifyTable.Invoke(null, [99L, ""]));

        var bandType = assembly.GetType("Test.IntegerPatternExec.Band")!;
        var createBand = bandType.GetMethod("Create", BindingFlags.Public | BindingFlags.Static)!;
        object MakeBand(long v)
        {
            var res = createBand.Invoke(null, [v])!;
            return res.GetType().GetProperty("Value")!.GetValue(res)!;
        }
        var optionSome = typeof(Trulic.Runtime.Option).GetMethod("Some")!.MakeGenericMethod(bandType);
        var optionNone = typeof(Trulic.Runtime.Option).GetMethod("None")!.MakeGenericMethod(bandType);
        var classifyOptionBand = functions.GetMethod("ClassifyOptionBand", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, classifyOptionBand.Invoke(null, [optionSome.Invoke(null, [MakeBand(1L)])]));
        Assert.Equal(2L, classifyOptionBand.Invoke(null, [optionSome.Invoke(null, [MakeBand(5L)])]));
        Assert.Equal(3L, classifyOptionBand.Invoke(null, [optionSome.Invoke(null, [MakeBand(3L)])]));
        Assert.Equal(0L, classifyOptionBand.Invoke(null, [optionNone.Invoke(null, null)]));

        var boxType = assembly.GetType("Test.IntegerPatternExec.Box")!;
        var wide = boxType.GetMethod("Wide", BindingFlags.Public | BindingFlags.Static)!;
        var classifyBox = functions.GetMethod("ClassifyBox", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, classifyBox.Invoke(null, [wide.Invoke(null, [11L])]));
        Assert.Equal(2L, classifyBox.Invoke(null, [wide.Invoke(null, [-1L])]));
        Assert.Equal(0L, classifyBox.Invoke(null, [wide.Invoke(null, [10L])]));

        var mixedTable = functions.GetMethod("MixedTable", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, mixedTable.Invoke(null, [1L, 0.5m]));
        Assert.Equal(0L, mixedTable.Invoke(null, [1L, 0.49m]));
        Assert.Equal(2L, mixedTable.Invoke(null, [2L, 1.00m]));

        var preciseDecimal = functions.GetMethod("PreciseDecimal", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, preciseDecimal.Invoke(null, [0.1234567890123456789012345679m]));
        Assert.Equal(0L, preciseDecimal.Invoke(null, [0.1234567890123456789012345678m]));

        var exactRational = functions.GetMethod("ExactRational", BindingFlags.Public | BindingFlags.Static)!;
        Assert.Equal(1L, exactRational.Invoke(null, [new Rational(1, 3)]));
        Assert.Equal(2L, exactRational.Invoke(null, [Rational.ParseExact("0.123456789012345678901234567892")]));
        Assert.Equal(0L, exactRational.Invoke(null, [Rational.ParseExact("0.123456789012345678901234567891")]));
    }

    private static MethodInfo LoadFunction(string source, string functionsTypeName, string methodName)
    {
        var assembly = LoadAssembly(source);
        var functionsType = assembly.GetType(functionsTypeName);
        Assert.NotNull(functionsType);
        var method = functionsType!.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        return method!;
    }

    private static Assembly LoadAssembly(params string[] sources) =>
        CompileEmitted(EmitModules(sources));

    private static List<(string HintName, string SourceText)> EmitModules(params string[] sources)
    {
        var modules = sources.Select(TrulicParser.Parse).ToList();
        var analysisErrors = SemanticAnalyzer.Analyze(modules).Diagnostics
            .Where(d => d.Severity == Diagnostics.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(analysisErrors.Count == 0,
            "Semantic analysis reported errors:\n" + string.Join(
                Environment.NewLine, analysisErrors.Select(d => $"  {d.Code}: {d.Message}")));

        var emitted = modules.SelectMany(module => CSharpEmitter.Emit(module, modules)).ToList();
        Assert.NotEmpty(emitted);
        return emitted;
    }

    private static Assembly CompileEmitted(IReadOnlyList<(string HintName, string SourceText)> emitted)
    {
        var compilation = RoslynReferences.CreateCompilation(
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)));

        using var peStream = new MemoryStream();
        var emitResult = compilation.Emit(peStream);
        Assert.True(emitResult.Success,
            "Emitted code failed to compile:\n" + string.Join(
                Environment.NewLine,
                emitResult.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => $"  {d.Location}: {d.GetMessage()}")));

        return Assembly.Load(peStream.ToArray());
    }
}





