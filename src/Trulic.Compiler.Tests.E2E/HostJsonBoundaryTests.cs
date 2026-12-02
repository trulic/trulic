using System.Reflection;
using System.Text.Json;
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
    [InlineData("null", null)]
    public void InlineUnion_UsesItsTaggedForm(string json, string? canonical)
    {
        if (canonical is null)
            Refused(Named("Dir"), json);
        else
            RoundTrip(Named("Dir"), json, canonical);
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
