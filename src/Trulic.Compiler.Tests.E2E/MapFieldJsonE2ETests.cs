using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// A shape's or an entity's field whose type holds a map is written by the
/// host's <c>JsonSerializer</c> in the form <c>Parse</c> reads (#1241): a map
/// is an object keyed by each key's text (a shape key as the JSON text of its
/// form), its values in their parsers' form, at any depth (a list of maps, an
/// optional map). Before, the host wrote a map as an array of
/// <c>{ "Key": …, "Value": … }</c> objects, which no parser reads.
/// </summary>
public class MapFieldJsonE2ETests
{
    private const string Module = """
        module Test.Maps

        type Code: String

        type Cents: Integer

        shape Point {
          X: Integer
          Y: Integer
        }

        union Dir {
          North
          Ahead(Steps: Integer)
        }

        shape Keys {
          ByName: Map<String, Integer>
          ByCode: Map<Code, Cents>
          ByPoint: Map<Point, String>
          Nested: List<Map<String, Integer>>
          Maybe: Option<Map<Integer, Dir>>
          Plain: Integer
        }

        entity Ledger {
          Id: Uuid
          Totals: Map<String, Cents>
        }
        """;

    private const string KeysJson =
        """{"ByName":{"a":1,"b":2},"ByCode":{"k":5},"ByPoint":{"{\u0022X\u0022:1,\u0022Y\u0022:2}":"p"},"Nested":[{"x":1},{}],"Maybe":{"3":{"$type":"Ahead","Steps":4},"7":{"$type":"North"}},"Plain":9}""";

    [Fact]
    public void AShapesMapFields_RoundTripThroughJsonSerializerAndParse()
    {
        var keys = Compile(Module).GetType("Test.Maps.Keys", throwOnError: true)!;

        var parsed = Parse(keys, KeysJson);
        var written = JsonSerializer.Serialize(parsed, keys);

        Assert.Equal(KeysJson, written);
        Assert.Equal(parsed, Parse(keys, written));
        Assert.Equal(parsed, JsonSerializer.Deserialize(written, keys));
    }

    [Fact]
    public void DraftValidationReusesDecodedStructuredMapKeys()
    {
        string[] keys = ["""{"X":1,"Y":2}""", """{"X":2,"Y":2}"""];
        var support = Compile(Module).GetType("Test.Maps.__TrulicParseSupport", throwOnError: true)!;
        var decode = support.GetMethod("KeyValue", BindingFlags.NonPublic | BindingFlags.Static)!
            .CreateDelegate<Func<string, object?>>();

        JsonElement[]? recorded = null;
        var result = Draft.Parse(keys, (_, _, draft) =>
        {
            var decoded = keys.Select(key => Assert.IsType<JsonElement>(decode(new string(key.AsSpan())))).ToArray();
            if (draft) recorded = decoded;
            return ParseResult.Success(decoded);
        });

        Assert.True(result.IsSuccess);
        Assert.Equal(keys, recorded!.Select(element => element.GetRawText()));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var validated = result.Value.Validate();
            Assert.True(validated.IsSuccess);
            Assert.Equal(recorded, validated.Value);
        }
    }

    /// <summary>An optional map that holds none is written as <c>null</c>,
    /// which the host read and <c>Parse</c> both read as none.</summary>
    [Fact]
    public void AnOptionalMapHoldingNone_RoundTripsAsNull()
    {
        var keys = Compile(Module).GetType("Test.Maps.Keys", throwOnError: true)!;
        const string json = """{"ByName":{},"ByCode":{},"ByPoint":{},"Nested":[],"Maybe":null,"Plain":1}""";

        var parsed = Parse(keys, json);
        var written = JsonSerializer.Serialize(parsed, keys);

        Assert.Equal(json, written);
        Assert.Equal(parsed, JsonSerializer.Deserialize(written, keys));
    }

    [Fact]
    public void AnEntitysMapField_RoundTripsThroughJsonSerializerAndParse()
    {
        var ledger = Compile(Module).GetType("Test.Maps.Ledger", throwOnError: true)!;
        const string json = """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","Totals":{"food":12,"rent":800}}""";

        var parsed = Parse(ledger, json);
        var written = JsonSerializer.Serialize(parsed, ledger);

        Assert.Equal(json, written);
        Assert.Equal(parsed, Parse(ledger, written));
        Assert.Equal(parsed, JsonSerializer.Deserialize(written, ledger));
    }

    /// <summary>A map field the parser refuses is refused by the host read too,
    /// naming the field.</summary>
    [Fact]
    public void AMapFieldItsParserRefuses_IsAJsonException()
    {
        var ledger = Compile(Module).GetType("Test.Maps.Ledger", throwOnError: true)!;

        var error = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","Totals":[{"Key":"food","Value":12}]}""", ledger));
        Assert.Contains("Ledger.Totals", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A generic shape's or entity's map field is written in the same form
    /// (#1241): the map an object keyed by each key's text, and a value of a
    /// type parameter in the form the host gives the type argument, as it
    /// gives a field of that type. (A type parameter orders nothing, so it is
    /// never a key, TRULIC2125.) <c>Parse</c> reads it with the caller's
    /// parser for the type argument, here <c>Integer</c>'s, <c>String</c>'s
    /// and <c>Point</c>'s own.
    /// </summary>
    private const string Generic = """
        module Test.Boxes

        shape Point {
          X: Integer
          Y: Integer
        }

        shape Box<T> {
          ByName: Map<String, T>
          ByPoint: Map<Point, T>
          Nested: List<Map<String, T>>
          Maybe: Option<Map<String, T>>
          One: T
        }

        entity Bag<T> {
          Id: Uuid
          Items: Map<String, T>
        }
        """;

    public static TheoryData<string, string, string> GenericCases() => new()
    {
        { "Box", "Integer", """{"ByName":{"a":1,"b":2},"ByPoint":{"{\u0022X\u0022:1,\u0022Y\u0022:2}":3},"Nested":[{"x":4},{}],"Maybe":{"m":6},"One":5}""" },
        { "Box", "Point", """{"ByName":{"a":{"X":1,"Y":2}},"ByPoint":{},"Nested":[],"Maybe":null,"One":{"X":0,"Y":0}}""" },
        { "Box", "String", """{"ByName":{"a":"x"},"ByPoint":{"{\u0022X\u0022:0,\u0022Y\u0022:7}":"q"},"Nested":[{"n":"y"}],"Maybe":{},"One":"z"}""" },
        { "Bag", "Integer", """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","Items":{"food":12,"rent":800}}""" },
    };

    [Theory]
    [MemberData(nameof(GenericCases))]
    public void AGenericDeclarationsMapFields_RoundTripThroughJsonSerializerAndParse(string declaration, string argument, string json)
    {
        var assembly = Compile(Generic);
        var (closed, parser) = Instantiate(assembly, declaration, argument);

        var parsed = Parse(closed, json, parser);
        var written = JsonSerializer.Serialize(parsed, closed);

        Assert.Equal(json, written);
        Assert.Equal(parsed, Parse(closed, written, parser));
        Assert.Equal(parsed, JsonSerializer.Deserialize(written, closed));
    }

    /// <summary>A generic map field the parser refuses is refused by the
    /// host read too, naming the field.</summary>
    [Fact]
    public void AGenericMapFieldItsParserRefuses_IsAJsonException()
    {
        var (bag, _) = Instantiate(Compile(Generic), "Bag", "Integer");

        var error = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","Items":{"food":"twelve"}}""", bag));
        Assert.Contains("Bag.Items", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A map field of a generic declaration that does not use every type
    /// parameter (#1241): its converter is generic over the parameters its
    /// field's type uses, in declaration order, and over none when it uses
    /// none. A converter generic over a parameter the field does not use had
    /// no argument the factory could match it against, so the host rejected
    /// the converter's attribute and neither wrote nor read the declaration.
    /// </summary>
    private const string PartlyGeneric = """
        module Test.Boxes

        shape Box<T> {
          Item: T
          Counts: Map<String, Integer>
        }

        shape Two<T, U> {
          A: T
          B: Map<String, U>
        }

        entity Bin<T> {
          Id: Uuid
          Item: T
          Counts: Map<String, Integer>
        }

        entity Pair<T, U> {
          Id: Uuid
          A: T
          B: Map<String, U>
        }
        """;

    public static TheoryData<string, string[], string> PartlyGenericCases() => new()
    {
        { "Box", ["Integer"], """{"Item":5,"Counts":{"a":1,"b":2}}""" },
        { "Two", ["String", "Integer"], """{"A":"x","B":{"k":2}}""" },
        { "Two", ["Integer", "String"], """{"A":7,"B":{"k":"v"}}""" },
        { "Bin", ["String"], """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","Item":"x","Counts":{"a":1}}""" },
        { "Pair", ["String", "Integer"], """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","A":"x","B":{"k":2}}""" },
    };

    [Theory]
    [MemberData(nameof(PartlyGenericCases))]
    public void AMapFieldUsingSomeTypeParameters_RoundTripsThroughJsonSerializerAndParse(
        string declaration, string[] arguments, string json)
    {
        var assembly = Compile(PartlyGeneric);
        var open = assembly.GetType($"Test.Boxes.{declaration}`{arguments.Length}", throwOnError: true)!;
        var closed = open.MakeGenericType([.. arguments.Select(a => a == "Integer" ? typeof(long) : typeof(string))]);
        var parsers = arguments.Select(ScalarParser).ToArray();

        var parsed = Parse(closed, json, parsers);
        var written = JsonSerializer.Serialize(parsed, closed);

        Assert.Equal(json, written);
        Assert.Equal(parsed, Parse(closed, written, parsers));
        Assert.Equal(parsed, JsonSerializer.Deserialize(written, closed));
    }

    /// <summary>The closed type and the parser <c>Parse</c> takes for its
    /// type argument: <c>Integer</c>'s and <c>String</c>'s read the scalar,
    /// <c>Point</c>'s is its own <c>ParseAt</c>.</summary>
    private static (Type Closed, Delegate Parser) Instantiate(Assembly assembly, string declaration, string argument)
    {
        var open = assembly.GetType($"Test.Boxes.{declaration}`1", throwOnError: true)!;
        switch (argument)
        {
            case "Integer":
                return (open.MakeGenericType(typeof(long)), ScalarParser(argument));
            case "String":
                return (open.MakeGenericType(typeof(string)), ScalarParser(argument));
            default:
                var point = assembly.GetType("Test.Boxes.Point", throwOnError: true)!;
                var parseAt = point.GetMethod("ParseAt", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;
                var func = typeof(Func<,,,>).MakeGenericType(
                    typeof(object), typeof(string), typeof(bool), typeof(Trulic.Runtime.ParseResult<>).MakeGenericType(point));
                return (open.MakeGenericType(point), parseAt.CreateDelegate(func));
        }
    }

    /// <summary>The parser <c>Parse</c> takes for an <c>Integer</c> or a
    /// <c>String</c> type argument: it reads the scalar.</summary>
    private static Delegate ScalarParser(string argument) => argument == "Integer"
        ? (Func<object?, string, bool, Trulic.Runtime.ParseResult<long>>)((raw, path, draft) =>
            Unwrap(raw) is long value
                ? Trulic.Runtime.ParseResult.Success(value)
                : Trulic.Runtime.ParseResult.Failure<long>(new Trulic.Runtime.ParseError(path, "InvalidFormat")))
        : (Func<object?, string, bool, Trulic.Runtime.ParseResult<string>>)((raw, path, draft) =>
            Unwrap(raw) is string value
                ? Trulic.Runtime.ParseResult.Success(value)
                : Trulic.Runtime.ParseResult.Failure<string>(new Trulic.Runtime.ParseError(path, "InvalidFormat")));

    private static object? Unwrap(object? raw) => raw switch
    {
        JsonElement { ValueKind: JsonValueKind.Number } number when number.TryGetInt64(out var value) => value,
        JsonElement { ValueKind: JsonValueKind.String } text => text.GetString(),
        _ => raw,
    };

    private static object Parse(Type type, string json, params Delegate[] parsers)
    {
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input, .. parsers])!;
        var errors = ((System.Collections.IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!)
            .Cast<object>().Select(e => e.ToString());
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!, string.Join("; ", errors));
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    internal static object Parse(Type type, string json)
    {
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        var errors = ((System.Collections.IEnumerable)result.GetType().GetProperty("Errors")!.GetValue(result)!)
            .Cast<object>().Select(e => e.ToString());
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!, string.Join("; ", errors));
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    internal static Assembly Compile(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the fixture:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "MapField_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The fixture did not compile");
        return Assembly.Load(peStream.ToArray());
    }
}
