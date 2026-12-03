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
        from policy in new[] { "global", "long", "list", "outer" }
        where policy != "outer" || depth > 1
        from global in new[] { JsonNumberHandling.Strict, JsonNumberHandling.WriteAsString }
        select new object[] { owner, depth, policy, global };

    [Fact]
    public void ThePositionGrid_IncludesEachTestedDepthAndOwner() => Assert.Equal(56, Positions().Count());

    [Theory]
    [MemberData(nameof(Positions))]
    public void IntegerPositions_FollowNumericMetadata(string owner, int depth, string policy, JsonNumberHandling global)
    {
        var type = Named(Name(owner, depth));
        var prefix = owner == "entity" ? Id : "";
        var local = global == JsonNumberHandling.Strict ? JsonNumberHandling.WriteAsString : JsonNumberHandling.Strict;
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if ((policy == "long" && info.Type == typeof(long)) ||
                (policy == "list" && info.Type == typeof(TrulicList<long>)) ||
                (policy == "outer" && (info.Type == typeof(TrulicList<TrulicList<long>>) ||
                                       info.Type == typeof(TrulicList<TrulicList<TrulicList<long>>>))))
                info.NumberHandling = local;
        });
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            NumberHandling = global,
        };
        const string integer = "9007199254740993";
        var handling = policy == (depth == 0 ? "long" : "list") ? local : global;
        var expected = handling == JsonNumberHandling.WriteAsString ? $"\"{integer}\"" : integer;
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

    [Fact]
    public void IntegerLists_RejectAnExplicitQuotingPolicyOnTheGeneratedProperty()
    {
        var type = Named("LocalLists");
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == type)
                info.Properties.Single(property => property.Name == "First").NumberHandling = JsonNumberHandling.WriteAsString;
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        var error = Assert.Throws<InvalidOperationException>(() =>
            JsonSerializer.Deserialize("""{"First":[42],"Second":[44]}""", type, options));
        Assert.Contains(nameof(JsonNumberHandling), error.Message, StringComparison.Ordinal);
        Assert.Contains("'First'", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, """{"First":["42","43"],"Second":[44,45]}""")]
    [InlineData(true, """{"First":["42","43"],"Second":["44","45"]}""")]
    public void IntegerLists_PropertyConvertersKeepParseReadsAndWriteTheWholeArray(bool recordPolicy, string expected)
    {
        var type = Named("LocalLists");
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != type)
                return;
            if (recordPolicy)
                info.NumberHandling = JsonNumberHandling.WriteAsString;
            else
                info.Properties.Single(property => property.Name == "First").NumberHandling = JsonNumberHandling.WriteAsString;

            foreach (var property in info.Properties.Where(property => recordPolicy || property.Name == "First"))
            {
                var original = Assert.IsAssignableFrom<JsonConverter<TrulicList<long>>>(property.CustomConverter);
                property.NumberHandling = null;
                property.CustomConverter = new QuotedIntegerList(original);
            }
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        var value = JsonSerializer.Deserialize("""{"First":[42.0,"43"],"Second":[44.0,45]}""", type, options);
        Assert.NotNull(value);
        Assert.Equal(expected, JsonSerializer.Serialize(value, type, options));
        Assert.Equal(value, JsonSerializer.Deserialize(expected, type, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"First":[42.0,"bad"],"Second":[44,45]}""", type, options));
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

        shape LocalLists {
          First: List<Integer>
          Second: List<Integer>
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

    private sealed class QuotedIntegerList(JsonConverter<TrulicList<long>> original) : JsonConverter<TrulicList<long>>
    {
        public override TrulicList<long> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            original.Read(ref reader, typeToConvert, options);

        public override void Write(Utf8JsonWriter writer, TrulicList<long> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var item in value)
                writer.WriteStringValue(item.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndArray();
        }
    }

    private sealed class HexWriter : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
            writer.WriteStringValue("0x" + value.ToString("X", CultureInfo.InvariantCulture));
    }
}
