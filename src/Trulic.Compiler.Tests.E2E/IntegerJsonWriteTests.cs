using System.Buffers;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

public class IntegerJsonWriteTests
{
    // Deeper lists repeat the same edge after the three nestings covered here.
    private static readonly int[] Depths = [0, 1, 2, 3];
    private static readonly string[] Owners = ["shape", "entity"];
    private static readonly Lazy<Assembly> Fixture = new(() => TimeTextJsonBoundaryGridTests.Compile(Module()));
    private const string Id = "\"Id\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",";

    public static IEnumerable<object[]> Positions() =>
        from owner in Owners
        from depth in Depths
        from mode in new[] { "default", "options", "typeQuotes", "typeStrict" }
        select new object[] { owner, depth, mode };

    [Fact]
    public void ThePositionGrid_IncludesEachTestedDepthAndOwner() => Assert.Equal(32, Positions().Count());

    [Theory]
    [MemberData(nameof(Positions))]
    public void IntegerPositions_FollowNumericMetadata(string owner, int depth, string mode)
    {
        var type = Named(Name(owner, depth));
        var prefix = owner == "entity" ? Id : "";
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(long))
                info.NumberHandling = mode switch
                {
                    "typeQuotes" => JsonNumberHandling.WriteAsString,
                    "typeStrict" => JsonNumberHandling.Strict,
                    _ => null,
                };
        });
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            NumberHandling = mode is "options" or "typeStrict" ? JsonNumberHandling.WriteAsString : JsonNumberHandling.Strict,
        };
        const string integer = "9007199254740993";
        var expected = mode is "options" or "typeQuotes" ? $"\"{integer}\"" : integer;
        var value = JsonSerializer.Deserialize($"{{{prefix}\"V\":{Nest(integer, "[", "]", depth)}}}", type, options);
        Assert.NotNull(value);
        var written = $"{{{prefix}\"V\":{Nest(expected, "[", "]", depth)}}}";
        Assert.Equal(written, JsonSerializer.Serialize(value, type, options));
        Assert.Equal(written, JsonSerializer.Serialize(JsonSerializer.Deserialize(written, type, options), type, options));
    }

    [Theory]
    [InlineData(JsonNumberHandling.Strict, "42")]
    [InlineData(JsonNumberHandling.WriteAsString, "\"42\"")]
    public void IntegerPositions_WriteAFormTheirReaderAccepts(JsonNumberHandling global, string scalar)
    {
        var options = new JsonSerializerOptions { NumberHandling = global, Converters = { new HexWriter() } };
        foreach (var depth in Depths)
        {
            var type = Named(Name("shape", depth));
            var input = $$"""{"V":{{Nest("42.0", "[", "]", depth)}}}""";
            var canonical = $$"""{"V":{{Nest(scalar, "[", "]", depth)}}}""";
            var value = JsonSerializer.Deserialize(input, type, options);
            Assert.Equal(canonical, JsonSerializer.Serialize(value, type, options));
            Assert.Equal(value, JsonSerializer.Deserialize(canonical, type, options));
        }
    }

    [Theory]
    [InlineData(JsonNumberHandling.Strict, JsonNumberHandling.WriteAsString, "\"42\"")]
    [InlineData(JsonNumberHandling.WriteAsString, JsonNumberHandling.Strict, "42")]
    public void IntegerWriter_UsesMetadataBeforeTheSerializerConfiguresTheLongContract(
        JsonNumberHandling global, JsonNumberHandling numeric, string expected)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(long))
                info.NumberHandling = numeric;
        });
        var options = new JsonSerializerOptions
        {
            NumberHandling = global,
            TypeInfoResolver = resolver,
            Converters = { new HexWriter() },
        };
        options.MakeReadOnly();
        var output = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(output))
            TrulicJson.WriteInteger(writer, 42, options);
        Assert.Equal(expected, Encoding.UTF8.GetString(output.WrittenSpan));
    }

    [Theory]
    [InlineData("Containers", """{"ByName":{"a":42},"Maps":[{"a":42}],"Rows":{"a":[42]},"Maybe":[42]}""")]
    [InlineData("Amount", "42")]
    [InlineData("Dir", """{"$type":"Ahead","Steps":42}""")]
    [InlineData("Numeric", """{"case":"Integer","value":42}""")]
    public void OtherWirePositions_KeepTheirCanonicalNumbers(string name, string json)
    {
        var type = Named(name);
        var options = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString };
        var value = JsonSerializer.Deserialize(json, type, options);
        Assert.NotNull(value);
        Assert.Equal(json, JsonSerializer.Serialize(value, type, options));
    }

    private static string Module() => """
        module Test.IntegerJson

        shape Containers {
          ByName: Map<String, Integer>
          Maps: List<Map<String, Integer>>
          Rows: Map<String, List<Integer>>
          Maybe: Option<List<Integer>>
        }

        type Amount: Integer
          check value > 0 rejects NonPositive("must be above zero")

        union Dir {
          Ahead(Steps: Integer)
        }

        union Numeric(Integer, Boolean) {
          Other
        }
        """ + "\n\n" + string.Join("\n\n", from owner in Owners
            from depth in Depths
            select $$"""
                {{owner}} {{Name(owner, depth)}} {
                  {{(owner == "entity" ? "Id: Uuid\n  " : "")}}V: {{Nest("Integer", "List<", ">", depth)}}
                }
                """);

    private static Type Named(string name) => Fixture.Value.GetType("Test.IntegerJson." + name, throwOnError: true)!;

    private static string Name(string owner, int depth) =>
        (owner == "entity" ? "Saved" : "Held") + depth.ToString(CultureInfo.InvariantCulture);

    private static string Nest(string value, string open, string close, int depth) =>
        string.Concat(Enumerable.Repeat(open, depth)) + value + string.Concat(Enumerable.Repeat(close, depth));

    private sealed class HexWriter : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
            writer.WriteStringValue("0x" + value.ToString("X", CultureInfo.InvariantCulture));
    }
}
