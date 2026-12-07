using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

public class HostJsonBoundaryTests
{
    private static readonly Lazy<Assembly> Fixture = new(() => TimeTextJsonBoundaryGridTests.Compile("""
        module Test.HostBoundary

        shape Scalars {
          Text: String
          Key: Uuid
          Count: Integer
          Valid: Boolean
        }

        shape Numbers {
          Count: Integer
          Amount: Decimal
        }

        shape GenericNumbers<T> {
          Quoted: Integer
          Plain: Integer
          V: T
        }

        shape Values {
          Maybe: Option<Integer>
          Names: List<String>
        }

        entity Saved {
          Id: Uuid
          Maybe: Option<Integer>
          Names: List<String>
        }

        union Dir {
          North
          Ahead(Steps: Integer)
        }

        shape Directions {
          V: Option<Dir>
        }

        union Group<T> {
          Items(Maybe: Option<T>, Names: List<T>, ByName: Map<String, T>)
        }

        type Positive: Integer
          check value > 0 rejects NotPositive("must be above zero")

        shape Amount {
          V: Positive
        }
        """));

    [Fact]
    public void AnUnrelatedModule_StillRuns()
    {
        var assembly = TimeTextJsonBoundaryGridTests.Compile("""
            module Test.Unrelated

            pure Identity(value: Integer): Integer {
              return value;
            }
            """);
        var functions = assembly.GetType("Test.Unrelated.UnrelatedFunctions", throwOnError: true)!;
        Assert.Equal(83L, functions.GetMethod("Identity")!.Invoke(null, [83L]));
    }

    [Theory]
    [InlineData("\\u00E9", "0f8fad5b-d9cb-469f-a165-70867728950e", "42", "true")]
    [InlineData("e\\u0301", "0f8fad5b-d9cb-469f-a165-70867728950e", "42", "true")]
    [InlineData("\\u00E9", "0f8fad5bd9cb469fa16570867728950e", "42", "true")]
    [InlineData("\\u00E9", "0f8fad5b-d9cb-469f-a165-70867728950e", "\"42\"", "true")]
    [InlineData("\\u00E9", "0f8fad5b-d9cb-469f-a165-70867728950e", "42", "\"true\"")]
    public void ScalarFields_ReadCanonicalValues(string text, string key, string count, string valid)
    {
        var type = Named("Scalars");
        var input = $$"""{"Text":"{{text}}","Key":"{{key}}","Count":{{count}},"Valid":{{valid}}}""";
        const string canonical = """{"Text":"\u00E9","Key":"0f8fad5b-d9cb-469f-a165-70867728950e","Count":42,"Valid":true}""";
        var value = RoundTrip(type, input, canonical);
        Assert.Equal("é", type.GetProperty("Text")!.GetValue(value));
        Assert.Equal(Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e"), type.GetProperty("Key")!.GetValue(value));
        Assert.Equal(42L, type.GetProperty("Count")!.GetValue(value));
        Assert.Equal(true, type.GetProperty("Valid")!.GetValue(value));
    }

    [Theory]
    [InlineData("bad", "42", "true")]
    [InlineData("0f8fad5bd9cb469fa16570867728950e", "\"4.2\"", "true")]
    [InlineData("0f8fad5bd9cb469fa16570867728950e", "42", "\"yes\"")]
    public void MalformedScalars_AreRefused(string key, string count, string valid) =>
        Refused(Named("Scalars"), $$"""{"Text":"a","Key":"{{key}}","Count":{{count}},"Valid":{{valid}}}""");

    public static IEnumerable<object[]> Containers() =>
        from type in new[] { "Values", "Saved" }
        from option in new[] { "", "null", "3", "{}", "\"no\"" }
        from list in new[] { "[]", "[\"a\"]", "[4]", "{}" }
        select new object[] { type, option, list };

    [Theory]
    [MemberData(nameof(Containers))]
    public void RecordContainers_FollowParse(string name, string option, string list)
    {
        const string id = "\"Id\":\"0f8fad5b-d9cb-469f-a165-70867728950e\",";
        var prefix = name == "Saved" ? id : "";
        var optional = option.Length == 0 ? "" : $"\"Maybe\":{option},";
        var input = $"{{{prefix}{optional}\"Names\":{list}}}";
        var type = Named(name);
        if (option is "{}" or "\"no\"" || list is "[4]" or "{}")
        {
            Refused(type, input);
            return;
        }
        var optionText = option.Length == 0 ? "null" : option;
        var canonical = $"{{{prefix}\"Maybe\":{optionText},\"Names\":{list}}}";
        var value = RoundTrip(type, input, canonical);
        Assert.Equal(option == "3" ? Option.Some(3L) : Option.None<long>(), type.GetProperty("Maybe")!.GetValue(value));
        Assert.Equal(list == "[]" ? TrulicList.Of<string>() : TrulicList.Of("a"), type.GetProperty("Names")!.GetValue(value));
    }

    [Theory]
    [InlineData("""{"$type":"North"}""", """{"$type":"North"}""")]
    [InlineData("""{"$type":"Ahead","Steps":"3"}""", """{"$type":"Ahead","Steps":3}""")]
    [InlineData("""{}""", null)]
    [InlineData("""{"$type":"West"}""", null)]
    [InlineData("""{"$type":"Ahead"}""", null)]
    [InlineData("""{"$type":"Ahead","Steps":"bad"}""", null)]
    [InlineData("""{"$type":"Ahead","Steps":null}""", null)]
    public void InlineUnion_UsesItsTaggedForm(string json, string? canonical)
    {
        if (canonical is null)
            Refused(Named("Dir"), json);
        else
            RoundTrip(Named("Dir"), json, canonical);
    }

    [Fact]
    public void InlineUnion_KeepsHostNullsAndOptionalFields()
    {
        var type = Named("Dir");
        var dto = typeof(NullableUnion<>).MakeGenericType(type);
        const string nullMember = """{"V":null}""";
        Assert.Null(JsonSerializer.Deserialize("null", type));
        Assert.Equal("null", JsonSerializer.Serialize((object?)null, type));
        Assert.Equal(nullMember, JsonSerializer.Serialize(Activator.CreateInstance(dto), dto));
        Assert.Null(dto.GetProperty("V")!.GetValue(JsonSerializer.Deserialize(nullMember, dto)));
        var directions = Named("Directions");
        var value = RoundTrip(directions, nullMember, nullMember);
        Assert.False((bool)directions.GetProperty("V")!.PropertyType.GetProperty("IsSome")!
            .GetValue(directions.GetProperty("V")!.GetValue(value))!);
    }

    [Fact]
    public void IntegerFields_KeepTheHostsWriteAsStringSetting()
    {
        var type = Named("Numbers");
        const string ordinary = """{"Count":42,"Amount":1.25}""";
        const string quoted = """{"Count":"42","Amount":1.25}""";
        var value = RoundTrip(type, quoted, ordinary);
        var options = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString };
        Assert.Equal(quoted, JsonSerializer.Serialize(value, type, options));
        Assert.Equal(value, JsonSerializer.Deserialize(quoted, type, options));
    }

    [Theory]
    [InlineData(JsonNumberHandling.Strict, JsonNumberHandling.WriteAsString, "\"42\"")]
    [InlineData(JsonNumberHandling.WriteAsString, JsonNumberHandling.Strict, "42")]
    public void IntegerFields_UseTheNumericTypeSettingBeforeTheGlobalSetting(
        JsonNumberHandling global, JsonNumberHandling numeric, string count)
    {
        var type = Named("Numbers");
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(long))
                info.NumberHandling = numeric;
        });
        var options = new JsonSerializerOptions { NumberHandling = global, TypeInfoResolver = resolver };
        var value = JsonSerializer.Deserialize("""{"Count":42.0,"Amount":1.25}""", type, options);
        var expected = $$"""{"Count":{{count}},"Amount":1.25}""";
        Assert.Equal(expected, JsonSerializer.Serialize(value, type, options));
        Assert.Equal(value, JsonSerializer.Deserialize(expected, type, options));
    }

    [Fact]
    public void IntegerFields_APropertyConverterCanKeepParseReadsAndWriteQuoted()
    {
        var type = Named("GenericNumbers`1").MakeGenericType(typeof(bool));
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type != type)
                return;
            var property = info.Properties.Single(candidate => candidate.Name == "Quoted");
            property.Name = "quoted";
            property.CustomConverter = new QuotedIntegerConverter(
                Assert.IsAssignableFrom<JsonConverter<long>>(property.CustomConverter));
        });
        var options = new JsonSerializerOptions { TypeInfoResolver = resolver };
        const string input = """{"quoted":42.0,"Plain":42,"V":true}""";
        const string quoted = """{"quoted":"42","Plain":42,"V":true}""";
        var value = JsonSerializer.Deserialize(input, type, options);
        Assert.Equal(quoted, JsonSerializer.Serialize(value, type, options));
        Assert.Equal(value, JsonSerializer.Deserialize(quoted, type, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"quoted":"bad","Plain":42,"V":true}""", type, options));
    }

    private sealed class QuotedIntegerConverter(JsonConverter<long> original) : JsonConverter<long>
    {
        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            original.Read(ref reader, typeToConvert, options);

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void InlineUnion_HostCanMoveItsCustomFormFromResolverToConverter()
    {
        var type = Named("Dir");
        var north = type.GetField("North", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        const string custom = """{"kind":"north"}""";
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == type)
                info.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    TypeDiscriminatorPropertyName = "kind",
                    DerivedTypes = { new JsonDerivedType(north.GetType(), "north") },
                };
        });
        var previous = new JsonSerializerOptions { TypeInfoResolver = resolver };
        Assert.Throws<InvalidOperationException>(() => JsonSerializer.Serialize(north, type, previous));
        Assert.Throws<InvalidOperationException>(() => JsonSerializer.Deserialize(custom, type, previous));

        var migrated = new JsonSerializerOptions();
        migrated.Converters.Add((JsonConverter)Activator.CreateInstance(typeof(NorthConverter<>).MakeGenericType(type), north)!);
        Assert.Equal(custom, JsonSerializer.Serialize(north, type, migrated));
        Assert.Equal(north, JsonSerializer.Deserialize(custom, type, migrated));
    }

    public sealed class NullableUnion<T> where T : class
    {
        public T? V { get; set; }
    }

    private sealed class NorthConverter<T>(T north) : JsonConverter<T> where T : class
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return document.RootElement.GetProperty("kind").GetString() == "north" ? north : throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", "north");
            writer.WriteEndObject();
        }
    }

    [Theory]
    [InlineData("3", "[4]", """{"k":5}""", true)]
    [InlineData("null", "[]", "{}", true)]
    [InlineData("{}", "[]", "{}", false)]
    [InlineData("null", "[{}]", "{}", false)]
    [InlineData("null", "[]", """{"k":[]}""", false)]
    [InlineData("null", "[]", "[]", false)]
    public void GenericCaseContainers_FollowTheFieldParsers(string option, string list, string map, bool valid)
    {
        var json = $$"""{"Maybe":{{option}},"Names":{{list}},"ByName":{{map}}}""";
        var type = Named("Group`1+Variants+Items").MakeGenericType(typeof(long));
        var parseType = Named("Group`1").MakeGenericType(typeof(long));
        Func<object?, string, bool, ParseResult<long>> parseLong = (raw, path, _) =>
            raw is JsonElement { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out var n)
            ? ParseResult.Success(n)
            : ParseResult.Failure<long>([new ParseError(path, "InvalidFormat")]);
        var tagged = """{"$type":"Items",""" + json[1..];
        var expected = Parse(parseType, tagged, parseLong);
        Assert.Equal(valid, expected is not null);
        if (expected is null)
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type));
            return;
        }
        var value = JsonSerializer.Deserialize(json, type)!;
        Assert.Equal(expected, value);
        Assert.Equal(json, JsonSerializer.Serialize(value, type));
        Assert.Equal(value, JsonSerializer.Deserialize(json, type));
    }

    [Theory]
    [InlineData("Positive", "3", "3")]
    [InlineData("Positive", "{}", null)]
    [InlineData("Positive", "0", null)]
    [InlineData("Amount", """{"V":3}""", """{"V":3}""")]
    [InlineData("Amount", """{"V":{}}""", null)]
    [InlineData("Amount", """{"V":0}""", null)]
    public void ConstrainedScalarAlias_UsesItsBaseValue(string name, string json, string? canonical)
    {
        if (canonical is null)
            Refused(Named(name), json);
        else
            RoundTrip(Named(name), json, canonical);
    }

    [Fact]
    public void IndependentModules_ShareTwoOptionsPerHost()
    {
        static Func<JsonSerializerOptions, Type, JsonSerializerOptions> OptionsFor(string module)
        {
            var assembly = TimeTextJsonBoundaryGridTests.Compile($"module {module}\n\nshape Box<T> {{\n V: T\n}}\n",
                ["NET6_0_OR_GREATER", "NET8_0_OR_GREATER"]);
            return assembly.GetType(module + ".__TrulicParseSupport", throwOnError: true)!
                .GetMethod("OptionsFor", BindingFlags.Static | BindingFlags.NonPublic)!
                .CreateDelegate<Func<JsonSerializerOptions, Type, JsonSerializerOptions>>();
        }

        var modules = new[] { OptionsFor("Cache.First"), OptionsFor("Cache.Second") };
        var hosts = new[] { new JsonSerializerOptions(), new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase } };
        foreach (var host in hosts)
        {
            host.MakeReadOnly(populateMissingResolver: true);
            var returned = new JsonSerializerOptions[32];
            Parallel.For(0, returned.Length, i =>
            {
                var optionsFor = modules[i % modules.Length];
                var type = (i / modules.Length) % 2 == 0 ? typeof(decimal) : typeof(DateTimeOffset);
                returned[i] = optionsFor(host, type);
            });
            var exact = returned[0];
            var time = returned[modules.Length];
            Assert.NotSame(host, exact);
            Assert.NotSame(host, time);
            Assert.Equal(2, returned.Distinct(ReferenceEqualityComparer.Instance).Count());
            foreach (var optionsFor in modules)
            {
                Assert.Same(exact, optionsFor(time, typeof(decimal)));
                Assert.Same(time, optionsFor(exact, typeof(DateTimeOffset)));
                Assert.Same(host.PropertyNamingPolicy, exact.PropertyNamingPolicy);
                Assert.Same(host.PropertyNamingPolicy, time.PropertyNamingPolicy);
            }
        }
        Assert.NotSame(modules[0](hosts[0], typeof(decimal)), modules[1](hosts[1], typeof(decimal)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedTargets_ShareOptionsAndKeepTheirDateRules(bool modernFirst)
    {
        static (Type Box, Type Case, Func<JsonSerializerOptions, Type, JsonSerializerOptions> OptionsFor) Module(string name, bool modern)
        {
            var source = $$"""
                module {{name}}

                shape Box<T> {
                  V: T
                }

                union Group<T> {
                  Item(V: T)
                }
                """;
            var assembly = TimeTextJsonBoundaryGridTests.Compile(source, modern ? ["NET6_0_OR_GREATER"] : []);
            var support = assembly.GetType(name + ".__TrulicParseSupport", throwOnError: true)!;
            return (assembly.GetType(name + ".Box`1", throwOnError: true)!.MakeGenericType(typeof(DateOnly)),
                assembly.GetType(name + ".Group`1+Variants+Item", throwOnError: true)!.MakeGenericType(typeof(DateOnly)),
                support.GetMethod("OptionsFor", BindingFlags.Static | BindingFlags.NonPublic)!
                    .CreateDelegate<Func<JsonSerializerOptions, Type, JsonSerializerOptions>>());
        }

        var modern = Module("Cache.Modern", modern: true);
        var legacy = Module("Cache.Legacy", modern: false);
        var host = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        host.MakeReadOnly(populateMissingResolver: true);
        var modules = modernFirst ? new[] { modern, legacy } : new[] { legacy, modern };
        var returned = new List<JsonSerializerOptions>();
        foreach (var (box, item, optionsFor) in modules)
        {
            returned.Add(optionsFor(host, typeof(DateTimeOffset)));
            returned.Add(optionsFor(host, typeof(decimal)));
            returned.Add(optionsFor(host, typeof(DateOnly)));
            var iso = JsonSerializer.Deserialize("""{"v":"2026-01-20"}""", box, host);
            Assert.Equal(new DateOnly(2026, 1, 20), box.GetProperty("V")!.GetValue(iso));
            const string cultureDate = """{"v":"01/20/2026"}""";
            var time = optionsFor(host, typeof(DateTimeOffset));
            var exact = optionsFor(host, typeof(decimal));
            if (box == legacy.Box)
            {
                Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(cultureDate, box, host));
                Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(cultureDate, box, time));
                Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(cultureDate, item, time));
            }
            else
            {
                Assert.Equal(iso, JsonSerializer.Deserialize(cultureDate, box, host));
                Assert.Equal(iso, JsonSerializer.Deserialize(cultureDate, box, exact));
                Assert.Equal(new DateOnly(2026, 1, 20), item.GetProperty("V")!.GetValue(JsonSerializer.Deserialize(cultureDate, item, exact)));
            }
        }
        Assert.Equal(2, returned.Distinct(ReferenceEqualityComparer.Instance).Count());
        foreach (var (_, _, optionsFor) in modules)
        {
            var time = optionsFor(host, typeof(DateTimeOffset));
            var exact = optionsFor(host, typeof(decimal));
            Assert.Same(time, optionsFor(exact, typeof(DateTimeOffset)));
            Assert.Same(exact, optionsFor(time, typeof(decimal)));
        }
        Assert.Same(modern.OptionsFor(host, typeof(DateTimeOffset)), modern.OptionsFor(host, typeof(DateOnly)));
        Assert.Same(legacy.OptionsFor(host, typeof(decimal)), legacy.OptionsFor(host, typeof(DateOnly)));
        Assert.Same(legacy.OptionsFor(host, typeof(DateTimeOffset)),
            legacy.OptionsFor(host, typeof(TrulicMap<DateOnly, DateTimeOffset>)));
    }

    private static Type Named(string name) => Fixture.Value.GetType("Test.HostBoundary." + name, throwOnError: true)!;

    private static object RoundTrip(Type type, string json, string canonical)
    {
        var expected = Parse(type, json);
        Assert.NotNull(expected);
        var value = JsonSerializer.Deserialize(json, type)!;
        Assert.Equal(expected, value);
        Assert.Equal(canonical, JsonSerializer.Serialize(value, type));
        Assert.Equal(value, JsonSerializer.Deserialize(canonical, type));
        return value;
    }

    private static void Refused(Type type, string json)
    {
        Assert.Null(Parse(type, json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type));
    }

    private static object? Parse(Type type, string json, params Delegate[] parsers)
    {
        var method = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!;
        object? input = method.GetParameters()[0].ParameterType == typeof(object)
            ? JsonSerializer.Deserialize<JsonElement>(json)
            : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)
                ?.ToDictionary(pair => pair.Key, pair => pair.Value.ValueKind == JsonValueKind.String
                    ? (object?)pair.Value.GetString()
                    : pair.Value, StringComparer.Ordinal);
        var result = method.Invoke(null, [input, .. parsers])!;
        return (bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!
            ? result.GetType().GetProperty("Value")!.GetValue(result)
            : null;
    }
}
