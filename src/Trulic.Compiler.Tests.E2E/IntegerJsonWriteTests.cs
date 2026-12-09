using System.Buffers;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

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

    public static IEnumerable<object[]> RecordPositions() =>
        from owner in Owners
        from depth in Depths.Skip(1)
        from policy in new[] { "global", "long", "list" }
        from global in new[] { JsonNumberHandling.Strict, JsonNumberHandling.WriteAsString }
        select new object[] { owner, depth, policy, global };

    [Fact]
    public void TheRecordGrid_IncludesEachTestedDepthAndOwner() => Assert.Equal(36, RecordPositions().Count());

    private static readonly string[] GenericArguments = ["Integer", "Line"];

    public static IEnumerable<object[]> GenericPositions() =>
        from owner in Owners
        from index in Enumerable.Range(0, GenericArguments.Length)
        from policy in new[] { "global", "long", "list", "custom" }
        from global in new[] { JsonNumberHandling.Strict, JsonNumberHandling.WriteAsString }
        select new object[] { owner, index, policy, global };

    [Fact]
    public void TheGenericGrid_IncludesEachArgumentAndOwner() => Assert.Equal(32, GenericPositions().Count());

    public static IEnumerable<object[]> ForwardedPolicies() =>
        from route in new[] { "global", "long", "list", "both", "split" }
        from global in new[] { JsonNumberHandling.Strict, JsonNumberHandling.WriteAsString }
        select new object[] { route, global };

    [Theory]
    [MemberData(nameof(ForwardedPolicies))]
    public void ListedGenericRecords_KeepThePolicyAtEachForwardedArgument(string route, JsonNumberHandling global)
    {
        var type = Named("ForwardedRows");
        var (options, scalarPolicy, listPolicy) = ForwardedOptions(route, global);
        var argument = IntegerToken("5", scalarPolicy);
        var listItem = IntegerToken("5", listPolicy);
        var count = IntegerToken("8", scalarPolicy);
        static string Sample(string count, string at) => $$"""{"Count":{{count}},"At":{{at}}}""";
        static string Wide(string argument, string listItem, string inner, string concrete) =>
            $$$"""{"Maybe":{{{argument}}},"ByParam":{"a":{{{argument}}}},"Slots":[{{{argument}}},null],"Held":[{{{argument}}}],"Inner":{{{inner}}},"Inners":[{{{inner}}}],"Concrete":{{{concrete}}},"Items":[{{{argument}}}],"Numbers":[{{{listItem}}}],"PlainOption":5,"PlainMap":{"a":5}}""";
        var canonical = Wide("5", "5", Sample("8", "5"), Sample("8", "5"));
        var ordinary = Wide(argument, listItem, Sample("8", argument), Sample(count, argument));
        string Wrapper(string wide, string value, string number)
        {
            var leaf = $$"""{"Value":{{value}},"Kids":[],"Count":8}""";
            var branch = $$"""{"Value":{{value}},"Kids":[{{leaf}}],"Count":{{number}}}""";
            return $$$"""{"rows":[{"Ordinary":[{{{wide}}}],"Branches":[{{{branch}}}],"ByKey":{"a":{{{canonical}}}}}]}""";
        }
        var input = Wrapper(canonical, "5", "8");
        var value = JsonSerializer.Deserialize(input, type, options);
        Assert.NotNull(value);
        var expected = Wrapper(ordinary, argument, count);
        Assert.Equal(expected, JsonSerializer.Serialize(value, type, options));
        var roundTrip = JsonSerializer.Deserialize(expected, type, options);
        Assert.Equal(value, roundTrip);
        Assert.Equal(expected, JsonSerializer.Serialize(roundTrip, type, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            input.Replace("\"Maybe\":5", "\"Maybe\":\"bad\"", StringComparison.Ordinal), type, options));
    }

    [Theory]
    [MemberData(nameof(ForwardedPolicies))]
    public void ListedGenericRecords_KeepThePolicyThroughUnionCases(string route, JsonNumberHandling global)
    {
        var type = Named("ForwardedUnionRows");
        var (options, scalarPolicy, _) = ForwardedOptions(route, global);
        static string Inline(string value) => $$"""{"$type":"Full","Item":{{value}},"Count":8}""";
        static string Tagged(string tag, string value) => $$"""{"case":"{{tag}}","value":{{value}}}""";
        static string MixedVariant(string value) => Tagged("Full", $$"""{"Item":{{value}},"Count":8}""");
        static string Document(string value)
        {
            var inline = Inline(value);
            var listCase = Tagged("""List\u003CT\u003E""", $"[{value}]");
            var recordCase = Tagged("""ForwardedSample\u003CT\u003E""", $$"""{"Count":8,"At":{{value}}}""");
            return """{"rows":[{""" + string.Join(",",
                $"\"Inline\":{inline}",
                $"\"InlineList\":[{inline}]",
                $"\"InlineOption\":{inline}",
                $"\"ListCase\":{listCase}",
                $"\"RecordCase\":{recordCase}",
                $"\"MixedInline\":{MixedVariant(value)}",
                $"\"Concrete\":{Inline("5")}") + "}]}";
        }

        var input = Document("5");
        var value = JsonSerializer.Deserialize(input, type, options);
        Assert.NotNull(value);
        var expected = Document(IntegerToken("5", scalarPolicy));
        Assert.Equal(expected, JsonSerializer.Serialize(value, type, options));
        var roundTrip = JsonSerializer.Deserialize(expected, type, options);
        Assert.Equal(value, roundTrip);
        Assert.Equal(expected, JsonSerializer.Serialize(roundTrip, type, options));

        const string invalid = "\"bad\"";
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            input.Replace(Inline("5"), Inline(invalid), StringComparison.Ordinal), type, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            input.Replace("""{"Count":8,"At":5}""", $$"""{"Count":8,"At":{{invalid}}}""", StringComparison.Ordinal), type, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            input.Replace(MixedVariant("5"), MixedVariant(invalid), StringComparison.Ordinal), type, options));
    }

    private static (JsonSerializerOptions Options, JsonNumberHandling Scalar, JsonNumberHandling List)
        ForwardedOptions(string route, JsonNumberHandling global)
    {
        var opposite = global == JsonNumberHandling.Strict ? JsonNumberHandling.WriteAsString : JsonNumberHandling.Strict;
        JsonNumberHandling? scalar = route is "long" or "both" or "split" ? opposite : null;
        JsonNumberHandling? list = route switch { "list" or "both" => opposite, "split" => global, _ => null };
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(long))
                info.NumberHandling = scalar;
            if (info.Type == typeof(TrulicList<long>))
                info.NumberHandling = list;
        });
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            NumberHandling = global,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        return (options, scalar ?? global, list ?? global);
    }

    [Theory]
    [MemberData(nameof(GenericPositions))]
    public void ListedGenericRecords_ApplyNumericMetadataAtTheArgumentBoundary(string owner, int index, string policy, JsonNumberHandling global)
    {
        var type = Named(Name(owner, index) + "GenericRows");
        var local = global == JsonNumberHandling.Strict ? JsonNumberHandling.WriteAsString : JsonNumberHandling.Strict;
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if ((policy == "long" && info.Type == typeof(long)) || (policy == "list" && info.Type == typeof(TrulicList<long>)))
                info.NumberHandling = local;
        });
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            NumberHandling = global,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        if (policy == "custom")
            options.Converters.Add(new HexWriter());

        const string integer = "9007199254740993";
        var scalar = IntegerToken(integer, policy == "long" ? local : global);
        var list = IntegerToken(integer, policy == "list" ? local : global);
        var id = owner == "entity" ? Id : "";
        string Box(string scalarToken, string listToken)
        {
            var argument = GenericArguments[index] switch
            {
                "Integer" => scalarToken,
                _ => $$"""{"Qty":{{scalarToken}},"Values":[{{listToken}}]}""",
            };
            return $"{{{id}\"Item\":{argument},\"Items\":[{argument}],\"Deep\":[[{argument}]],\"Concrete\":[{listToken}],\"Grid\":[[{listToken}]]}}";
        }
        var canonical = Box(integer, integer);
        string Wrapper(string box) => $$$"""{"rows":[{"Ordinary":[{{{box}}}],"ByKey":{"a":{{{canonical}}}}}]}""";
        var value = JsonSerializer.Deserialize(Wrapper(canonical), type, options);
        Assert.NotNull(value);
        var expected = Wrapper(Box(scalar, list));
        Assert.Equal(expected, JsonSerializer.Serialize(value, type, options));
        var roundTrip = JsonSerializer.Deserialize(expected, type, options);
        Assert.Equal(value, roundTrip);
        Assert.Equal(expected, JsonSerializer.Serialize(roundTrip, type, options));
    }

    [Theory]
    [MemberData(nameof(RecordPositions))]
    public void ListedRecords_UseDeclaredFieldFormattingAndNames(string owner, int depth, string policy, JsonNumberHandling global)
    {
        var type = Named(Name(owner, depth) + "Records");
        var local = global == JsonNumberHandling.Strict ? JsonNumberHandling.WriteAsString : JsonNumberHandling.Strict;
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if ((policy == "long" && info.Type == typeof(long)) || (policy == "list" && info.Type == typeof(TrulicList<long>)))
                info.NumberHandling = local;
        });
        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = resolver,
            NumberHandling = global,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        };
        var id = owner == "entity" ? Id : "";
        const string integer = "9007199254740993";
        var count = IntegerToken(integer, policy == "long" ? local : global);
        var listPolicy = policy == "list" ? local : global;
        var canonical = $"{{{id}\"Count\":{integer},\"Items\":[{integer},42]}}";
        var formatted = $"{{{id}\"Count\":{count},\"Items\":[{IntegerToken(integer, listPolicy)},{IntegerToken("42", listPolicy)}]}}";
        string Wrapper(string detail)
        {
            var row = $$"""{"Ordinary":{{detail}},"ByKey":{"a":{{canonical}}},"Maybe":{{canonical}}}""";
            return $$"""{"payload":{{Nest(row, "[", "]", depth)}}}""";
        }
        var value = JsonSerializer.Deserialize(Wrapper(canonical), type, options);
        Assert.NotNull(value);
        var expected = Wrapper(formatted);
        Assert.Equal(expected, JsonSerializer.Serialize(value, type, options));
        var roundTrip = JsonSerializer.Deserialize(expected, type, options);
        Assert.Equal(value, roundTrip);
        Assert.Equal(expected, JsonSerializer.Serialize(roundTrip, type, options));
    }

    [Fact]
    public void ListedRecords_KeepTimeAndExactNumberRoutesCanonical()
    {
        var type = Named("CanonicalRoot");
        var options = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString };
        const string json = """{"Rows":[{"Timed":[{"Count":42,"At":"2026-01-20T08:00:00Z"}],"Exact":[{"Count":42,"At":1.25}]}]}""";
        var value = JsonSerializer.Deserialize(json, type, options);
        Assert.NotNull(value);
        Assert.Equal(json, JsonSerializer.Serialize(value, type, options));
    }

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
    public void IntegerWriter_RejectsMutableOptionsWithoutSealingTheirResolver()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output);
        Assert.Throws<ArgumentException>("options", () => TrulicJson.WriteInteger(writer, 42, options));
        resolver.Modifiers.Add(_ => { });
        Assert.False(options.IsReadOnly);
        Assert.Equal(0, writer.BytesPending);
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

        shape Sample<T> {
          Count: Integer
          At: T
        }

        shape CanonicalFields {
          Timed: List<Sample<Instant>>
          Exact: List<Sample<Decimal>>
        }

        shape CanonicalRoot {
          Rows: List<CanonicalFields>
        }

        shape ForwardedSample<T> {
          Count: Integer
          At: T
        }

        shape Wide<T> {
          Maybe: Option<T>
          ByParam: Map<String, T>
          Slots: List<Option<T>>
          Held: Option<List<T>>
          Inner: ForwardedSample<T>
          Inners: List<ForwardedSample<T>>
          Concrete: ForwardedSample<Integer>
          Items: List<T>
          Numbers: List<Integer>
          PlainOption: Option<Integer>
          PlainMap: Map<String, Integer>
        }

        shape Branch<T> {
          Value: T
          Kids: List<Branch<T>>
          Count: Integer
        }

        shape ForwardedRow {
          Ordinary: List<Wide<Integer>>
          Branches: List<Branch<Integer>>
          ByKey: Map<String, Wide<Integer>>
        }

        shape ForwardedRows {
          Rows: List<ForwardedRow>
        }

        union ForwardedSlot<T> {
          Empty
          Full(Item: T, Count: Integer)
        }

        union ForwardedListCase<T>(List<T>, Line)

        union ForwardedMixedCase<T>(ForwardedSample<T>, Line) {
          Full(Item: T, Count: Integer)
        }

        shape ForwardedUnionRow<T> {
          Inline: ForwardedSlot<T>
          InlineList: List<ForwardedSlot<T>>
          InlineOption: Option<ForwardedSlot<T>>
          ListCase: ForwardedListCase<T>
          RecordCase: ForwardedMixedCase<T>
          MixedInline: ForwardedMixedCase<T>
          Concrete: ForwardedSlot<Integer>
        }

        shape ForwardedUnionRows {
          Rows: List<ForwardedUnionRow<Integer>>
        }

        shape Line {
          Qty: Integer
          Values: List<Integer>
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
                """) + "\n\n" + string.Join("\n\n", from owner in Owners
            let detail = owner == "entity" ? "SavedDetail" : "HeldDetail"
            let row = detail + "Row"
            select $$"""
                {{owner}} {{detail}} {
                  {{(owner == "entity" ? "Id: Uuid\n  " : "")}}Count: Integer
                  Items: List<Integer>
                }

                shape {{row}} {
                  Ordinary: {{detail}}
                  ByKey: Map<String, {{detail}}>
                  Maybe: Option<{{detail}}>
                }

                {{string.Join("\n\n", Depths.Skip(1).Select(depth => $$"""
                    shape {{Name(owner, depth)}}Records {
                      Payload: {{Nest(row, "List<", ">", depth)}}
                    }
                    """))}}
                """) + "\n\n" + string.Join("\n\n", from owner in Owners
            let box = owner == "entity" ? "SavedBox" : "HeldBox"
            select $$"""
                {{owner}} {{box}}<T> {
                  {{(owner == "entity" ? "Id: Uuid\n  " : "")}}Item: T
                  Items: List<T>
                  Deep: List<List<T>>
                  Concrete: List<Integer>
                  Grid: List<List<Integer>>
                }

                {{string.Join("\n\n", GenericArguments.Select((argument, index) => $$"""
                    shape {{Name(owner, index)}}GenericPair {
                      Ordinary: List<{{box}}<{{argument}}>>
                      ByKey: Map<String, {{box}}<{{argument}}>>
                    }

                    shape {{Name(owner, index)}}GenericRows {
                      Rows: List<{{Name(owner, index)}}GenericPair>
                    }
                    """))}}
                """);

    private static Type Named(string name) => Fixture.Value.GetType("Test.IntegerJson." + name, throwOnError: true)!;

    private static string Name(string owner, int depth) =>
        (owner == "entity" ? "Saved" : "Held") + depth.ToString(CultureInfo.InvariantCulture);

    private static string Nest(string value, string open, string close, int depth) =>
        string.Concat(Enumerable.Repeat(open, depth)) + value + string.Concat(Enumerable.Repeat(close, depth));

    private static string IntegerToken(string value, JsonNumberHandling handling) =>
        handling == JsonNumberHandling.WriteAsString ? $"\"{value}\"" : value;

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
