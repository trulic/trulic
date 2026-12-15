using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Compiler.Tests.E2E;

public class UnionJsonRoundTripTests
{
    private static readonly Lazy<Assembly> PositionsFixture = new(() => TimeTextJsonBoundaryGridTests.Compile(PositionsModule));
    private static readonly Lazy<Assembly> ControlRoutesFixture = new(() => TimeTextJsonBoundaryGridTests.Compile(ControlRoutesModule));
    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public void ConcreteContainerCaseFields_RoundTripAndMatchParse()
    {
        var countsUnion = PositionType("Counts`1").MakeGenericType(typeof(long));
        var countsItem = PositionType("Counts`1+Variants+Item").MakeGenericType(typeof(long));
        var parsedCounts = Parse(countsUnion, new Dictionary<string, object?>
        {
            ["$type"] = "Item",
            ["Count"] = 3L,
            ["Value"] = 1L,
        }, ParseLong);
        const string countsJson = """{"Count":3,"Value":1}""";
        var deserializedCounts = JsonSerializer.Deserialize(countsJson, countsItem);
        Assert.Equal(parsedCounts, deserializedCounts);
        Assert.Equal(countsJson, JsonSerializer.Serialize(deserializedCounts, countsItem));
        Assert.Equal(deserializedCounts, JsonSerializer.Deserialize(countsJson, countsItem));

        var parsedNoneCounts = Parse(countsUnion, new Dictionary<string, object?>
        {
            ["$type"] = "Item",
            ["Count"] = null,
            ["Value"] = 1L,
        }, ParseLong);
        const string countsNullJson = """{"Count":null,"Value":1}""";
        var deserializedNullCounts = JsonSerializer.Deserialize(countsNullJson, countsItem);
        Assert.Equal(parsedNoneCounts, deserializedNullCounts);
        Assert.Equal(countsNullJson, JsonSerializer.Serialize(deserializedNullCounts, countsItem));
        Assert.Equal(parsedNoneCounts, JsonSerializer.Deserialize("""{"Value":1}""", countsItem));

        AssertParseFails(countsUnion, new Dictionary<string, object?>
        {
            ["$type"] = "Item",
            ["Count"] = "x",
            ["Value"] = 1L,
        }, ParseLong);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Count":"x","Value":1}""", countsItem));

        var namesUnion = PositionType("Names`1").MakeGenericType(typeof(long));
        var namesItem = PositionType("Names`1+Variants+Item").MakeGenericType(typeof(long));
        var parsedNames = Parse(namesUnion, new Dictionary<string, object?>
        {
            ["$type"] = "Item",
            ["Names"] = new object?[] { "a" },
            ["Value"] = 1L,
        }, ParseLong);
        const string namesJson = """{"Names":["a"],"Value":1}""";
        var deserializedNames = JsonSerializer.Deserialize(namesJson, namesItem);
        Assert.Equal(parsedNames, deserializedNames);
        Assert.Equal(namesJson, JsonSerializer.Serialize(deserializedNames, namesItem));
        Assert.Equal(deserializedNames, JsonSerializer.Deserialize(namesJson, namesItem));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Names":null,"Value":1}""", namesItem));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Names":[1],"Value":1}""", namesItem));

        var scoresUnion = PositionType("Scores`1").MakeGenericType(typeof(long));
        var scoresItem = PositionType("Scores`1+Variants+Item").MakeGenericType(typeof(long));
        var parsedScores = Parse(scoresUnion, new Dictionary<string, object?>
        {
            ["$type"] = "Item",
            ["Scores"] = new Dictionary<string, object?> { ["a"] = 7L },
            ["Value"] = 1L,
        }, ParseLong);
        const string scoresJson = """{"Scores":{"a":7},"Value":1}""";
        var deserializedScores = JsonSerializer.Deserialize(scoresJson, scoresItem);
        Assert.Equal(parsedScores, deserializedScores);
        Assert.Equal(scoresJson, JsonSerializer.Serialize(deserializedScores, scoresItem));
        Assert.Equal(deserializedScores, JsonSerializer.Deserialize(scoresJson, scoresItem));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Scores":null,"Value":1}""", scoresItem));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Scores":{"a":"x"},"Value":1}""", scoresItem));
    }

    [Fact]
    public void RequiredInlineUnionFields_RefuseNullAndKeepValidAndOptionForms()
    {
        var lone = PositionType("Lone");
        AssertParseFails(lone, new Dictionary<string, object?> { ["Heading"] = null });
        Assert.Equal("$.Heading", Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize("""{"Heading":null}""", lone)).Path);

        var parsedLone = Parse(lone, new Dictionary<string, object?>
        {
            ["Heading"] = new Dictionary<string, object?> { ["$type"] = "North" },
        });
        const string loneJson = """{"Heading":{"$type":"North"}}""";
        var deserializedLone = JsonSerializer.Deserialize(loneJson, lone);
        Assert.Equal(parsedLone, deserializedLone);
        Assert.Equal(loneJson, JsonSerializer.Serialize(deserializedLone, lone));
        Assert.Equal(deserializedLone, JsonSerializer.Deserialize(loneJson, lone));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Heading":{"$type":"West"}}""", lone));

        var genericLone = PositionType("GenericLone");
        AssertParseFails(genericLone, new Dictionary<string, object?> { ["Hold"] = null });
        Assert.Equal("$.Hold", Assert.Throws<JsonException>(() =>
            JsonSerializer.Deserialize("""{"Hold":null}""", genericLone)).Path);

        var parsedGenericLone = Parse(genericLone, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?>
            {
                ["$type"] = "Item",
                ["Count"] = 3L,
                ["Value"] = 1L,
            },
        });
        const string genericLoneJson = """{"Hold":{"$type":"Item","Count":3,"Value":1}}""";
        var deserializedGenericLone = JsonSerializer.Deserialize(genericLoneJson, genericLone);
        Assert.Equal(parsedGenericLone, deserializedGenericLone);
        Assert.Equal(genericLoneJson, JsonSerializer.Serialize(deserializedGenericLone, genericLone));
        Assert.Equal(deserializedGenericLone, JsonSerializer.Deserialize(genericLoneJson, genericLone));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"$type":"Item","Count":"x","Value":1}}""", genericLone));

        var optionHolder = PositionType("OptionHolder");
        var parsedAllNone = Parse(optionHolder, new Dictionary<string, object?>
        {
            ["Dir"] = null,
            ["Counts"] = null,
            ["Load"] = null,
        });
        const string allNoneJson = """{"Dir":null,"Counts":null,"Load":null}""";
        var deserializedAllNone = JsonSerializer.Deserialize(allNoneJson, optionHolder);
        Assert.Equal(parsedAllNone, deserializedAllNone);
        Assert.Equal(allNoneJson, JsonSerializer.Serialize(deserializedAllNone, optionHolder));
        Assert.Equal(parsedAllNone, JsonSerializer.Deserialize("{}", optionHolder));

        var timedLone = PositionType("TimedLone");
        AssertParseFails(timedLone, new Dictionary<string, object?> { ["Event"] = null });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Event":null}""", timedLone));
        var parsedTimed = Parse(timedLone, new Dictionary<string, object?>
        {
            ["Event"] = new Dictionary<string, object?>
            {
                ["$type"] = "At",
                ["When"] = "2026-01-20T08:00:00Z",
            },
        });
        const string timedJson = """{"Event":{"$type":"At","When":"2026-01-20T08:00:00Z"}}""";
        var deserializedTimed = JsonSerializer.Deserialize(timedJson, timedLone);
        Assert.Equal(parsedTimed, deserializedTimed);
        Assert.Equal(timedJson, JsonSerializer.Serialize(deserializedTimed, timedLone));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Event":{"$type":"At","When":"2026-01-20T08:00:00"}}""", timedLone));
    }

    [Fact]
    public void GenericTypeCaseUnion_RoundTripsTaggedFormForEveryCase()
    {
        var direct = PositionType("Direct");

        var parsedList = Parse(direct, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?>
            {
                ["case"] = "List<T>",
                ["value"] = new object?[] { 5L },
            },
        });
        const string listEscaped = """{"Hold":{"case":"List\u003CT\u003E","value":[5]}}""";
        const string listUnescaped = """{"Hold":{"case":"List<T>","value":[5]}}""";
        Assert.Equal(listEscaped, JsonSerializer.Serialize(parsedList, direct));
        Assert.Equal(listUnescaped, JsonSerializer.Serialize(parsedList, direct, Unescaped));
        var roundTripList = JsonSerializer.Deserialize(listEscaped, direct);
        Assert.Equal(parsedList, roundTripList);
        Assert.Equal(parsedList, JsonSerializer.Deserialize(listUnescaped, direct));

        var parsedLine = Parse(direct, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?>
            {
                ["case"] = "Line",
                ["value"] = new Dictionary<string, object?> { ["Qty"] = 9L },
            },
        });
        const string lineJson = """{"Hold":{"case":"Line","value":{"Qty":9}}}""";
        Assert.Equal(lineJson, JsonSerializer.Serialize(parsedLine, direct));
        var roundTripLine = JsonSerializer.Deserialize(lineJson, direct);
        Assert.Equal(parsedLine, roundTripLine);
        Assert.Equal(lineJson, JsonSerializer.Serialize(roundTripLine, direct));

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", direct));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":{"case":"List<T>","value":["x"]}}""", direct));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":{"case":"List<Integer>","value":[5]}}""", direct));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":{"case":"Line","value":{"Qty":"x"}}}""", direct));
    }

    [Fact]
    public void MixedAndMultiParamGenericUnions_RoundTripAndRefuseInvalidInput()
    {
        var directMixed = PositionType("DirectMixed");
        foreach (var (input, json) in new (Dictionary<string, object?> Input, string Json)[]
        {
            (new() { ["Hold"] = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 4L } } },
                """{"Hold":{"case":"List<T>","value":[4]}}"""),
            (new() { ["Hold"] = new Dictionary<string, object?> { ["case"] = "Line", ["value"] = new Dictionary<string, object?> { ["Qty"] = 6L } } },
                """{"Hold":{"case":"Line","value":{"Qty":6}}}"""),
            (new() { ["Hold"] = new Dictionary<string, object?> { ["case"] = "Empty", ["value"] = new Dictionary<string, object?>() } },
                """{"Hold":{"case":"Empty","value":{}}}"""),
            (new() { ["Hold"] = new Dictionary<string, object?> { ["case"] = "Note", ["value"] = new Dictionary<string, object?> { ["Count"] = 2L, ["Value"] = 8L } } },
                """{"Hold":{"case":"Note","value":{"Count":2,"Value":8}}}"""),
        })
        {
            var parsed = Parse(directMixed, input);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, directMixed, Unescaped));
            var read = JsonSerializer.Deserialize(json, directMixed);
            Assert.Equal(parsed, read);
            Assert.Equal(json, JsonSerializer.Serialize(read, directMixed, Unescaped));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"case":"Note","value":{"Count":"x","Value":8}}}""", directMixed));

        var directEither = PositionType("DirectEither");
        foreach (var (input, json) in new (Dictionary<string, object?> Input, string Json)[]
        {
            (new() { ["Hold"] = new Dictionary<string, object?> { ["case"] = "List<A>", ["value"] = new object?[] { 5L } } },
                """{"Hold":{"case":"List<A>","value":[5]}}"""),
            (new() { ["Hold"] = new Dictionary<string, object?> { ["case"] = "Map<String, B>", ["value"] = new Dictionary<string, object?> { ["k"] = new Dictionary<string, object?> { ["Qty"] = 3L } } } },
                """{"Hold":{"case":"Map<String, B>","value":{"k":{"Qty":3}}}}"""),
        })
        {
            var parsed = Parse(directEither, input);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, directEither, Unescaped));
            Assert.Equal(parsed, JsonSerializer.Deserialize(json, directEither));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":{"case":"List<A>","value":["x"]}}""", directEither));

        var directDual = PositionType("DirectDual");
        var parsedDual = Parse(directDual, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?>
            {
                ["$type"] = "Both",
                ["First"] = 5L,
                ["Second"] = "ok",
                ["Count"] = 2L,
            },
        });
        const string dualJson = """{"Hold":{"$type":"Both","First":5,"Second":"ok","Count":2}}""";
        Assert.Equal(dualJson, JsonSerializer.Serialize(parsedDual, directDual));
        Assert.Equal(parsedDual, JsonSerializer.Deserialize(dualJson, directDual));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", directDual));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"$type":"Both","First":5,"Second":"ok","Count":"x"}}""", directDual));
    }

    [Fact]
    public void ListOptionAndMapPositions_RoundTripAndRefuseInvalidInput()
    {
        var dirMap = new Dictionary<string, object?> { ["$type"] = "North" };
        var countsMap = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = 1L };
        var loadListMap = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 5L } };
        var loadLineMap = new Dictionary<string, object?> { ["case"] = "Line", ["value"] = new Dictionary<string, object?> { ["Qty"] = 7L } };

        // List element position
        var listHolder = PositionType("ListHolder");
        var parsedList = Parse(listHolder, new Dictionary<string, object?>
        {
            ["Dirs"] = new object?[] { dirMap },
            ["Counts"] = new object?[] { countsMap },
            ["Loads"] = new object?[] { loadListMap, loadLineMap },
        });
        const string listJson =
            """{"Dirs":[{"$type":"North"}],"Counts":[{"$type":"Item","Count":3,"Value":1}],"Loads":[{"case":"List<T>","value":[5]},{"case":"Line","value":{"Qty":7}}]}""";
        AssertWireRoundTrip(listHolder, parsedList, listJson);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            listJson.Replace("""{"$type":"North"}""", "null", StringComparison.Ordinal), listHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            listJson.Replace("\"Count\":3", "\"Count\":\"x\"", StringComparison.Ordinal), listHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            listJson.Replace("[5]", """["x"]""", StringComparison.Ordinal), listHolder));

        // Option position
        var optionHolder = PositionType("OptionHolder");
        var parsedOption = Parse(optionHolder, new Dictionary<string, object?>
        {
            ["Dir"] = dirMap,
            ["Counts"] = countsMap,
            ["Load"] = loadListMap,
        });
        const string optionJson =
            """{"Dir":{"$type":"North"},"Counts":{"$type":"Item","Count":3,"Value":1},"Load":{"case":"List<T>","value":[5]}}""";
        AssertWireRoundTrip(optionHolder, parsedOption, optionJson);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            optionJson.Replace("""{"$type":"North"}""", """{"$type":"Bad"}""", StringComparison.Ordinal), optionHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            optionJson.Replace("\"Count\":3", "\"Count\":\"x\"", StringComparison.Ordinal), optionHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            optionJson.Replace("[5]", """["x"]""", StringComparison.Ordinal), optionHolder));

        // Map value position
        var mapHolder = PositionType("MapHolder");
        var parsedMap = Parse(mapHolder, new Dictionary<string, object?>
        {
            ["Dirs"] = new Dictionary<string, object?> { ["k"] = dirMap },
            ["Counts"] = new Dictionary<string, object?> { ["k"] = countsMap },
            ["Loads"] = new Dictionary<string, object?> { ["a"] = loadListMap, ["b"] = loadLineMap },
        });
        const string mapJson =
            """{"Dirs":{"k":{"$type":"North"}},"Counts":{"k":{"$type":"Item","Count":3,"Value":1}},"Loads":{"a":{"case":"List<T>","value":[5]},"b":{"case":"Line","value":{"Qty":7}}}}""";
        AssertWireRoundTrip(mapHolder, parsedMap, mapJson);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            mapJson.Replace("""{"$type":"North"}""", "null", StringComparison.Ordinal), mapHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            mapJson.Replace("\"Count\":3", "\"Count\":\"x\"", StringComparison.Ordinal), mapHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            mapJson.Replace("[5]", """["x"]""", StringComparison.Ordinal), mapHolder));
    }

    [Fact]
    public void NestedGenericRecordArgument_RoundTripsAndRefusesInvalidInput()
    {
        var boxHolder = PositionType("BoxHolder");
        var parsed = Parse(boxHolder, new Dictionary<string, object?>
        {
            ["DirBox"] = new Dictionary<string, object?>
            {
                ["V"] = new Dictionary<string, object?> { ["$type"] = "North" },
            },
            ["CountsBox"] = new Dictionary<string, object?>
            {
                ["V"] = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = 1L },
            },
            ["LoadBox"] = new Dictionary<string, object?>
            {
                ["V"] = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 5L } },
            },
        });
        const string json =
            """{"DirBox":{"V":{"$type":"North"}},"CountsBox":{"V":{"$type":"Item","Count":3,"Value":1}},"LoadBox":{"V":{"case":"List<T>","value":[5]}}}""";
        AssertWireRoundTrip(boxHolder, parsed, json);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("""{"$type":"North"}""", """{"$type":"Bad"}""", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("""{"$type":"Item","Count":3,"Value":1}""", "null", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("\"Count\":3", "\"Count\":\"x\"", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("""{"case":"List<T>","value":[5]}""", "null", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("[5]", """["x"]""", StringComparison.Ordinal), boxHolder));

        // Standalone Box<Dir> and Box<Loaded<Integer>>
        var boxDef = PositionType("Box`1");
        var dirType = PositionType("Dir");
        var boxDir = boxDef.MakeGenericType(dirType);
        const string boxDirJson = """{"V":{"$type":"North"}}""";
        var readBoxDir = JsonSerializer.Deserialize(boxDirJson, boxDir);
        Assert.NotNull(readBoxDir);
        Assert.Equal(boxDirJson, JsonSerializer.Serialize(readBoxDir, boxDir));

        var loadedInt = PositionType("Loaded`1").MakeGenericType(typeof(long));
        var boxLoaded = boxDef.MakeGenericType(loadedInt);
        const string boxLoadedJson = """{"V":{"case":"List<T>","value":[5]}}""";
        var readBoxLoaded = JsonSerializer.Deserialize(boxLoadedJson, boxLoaded);
        Assert.NotNull(readBoxLoaded);
        Assert.Equal(boxLoadedJson, JsonSerializer.Serialize(readBoxLoaded, boxLoaded, Unescaped));
        Assert.Equal(readBoxLoaded, JsonSerializer.Deserialize(boxLoadedJson, boxLoaded));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":null}""", boxLoaded));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":{"case":"List<T>","value":["x"]}}""", boxLoaded));

        var countsOfDirItem = PositionType("Counts`1+Variants+Item").MakeGenericType(dirType);
        const string countsOfDirJson = """{"Count":3,"Value":{"$type":"North"}}""";
        var readCountsOfDir = JsonSerializer.Deserialize(countsOfDirJson, countsOfDirItem);
        Assert.NotNull(readCountsOfDir);
        Assert.Equal(countsOfDirJson, JsonSerializer.Serialize(readCountsOfDir, countsOfDirItem));
    }

    [Fact]
    public void UnionCaseFieldPositions_RoundTripAndRefuseInvalidInput()
    {
        // Non-generic inline union holding Dir, Counts<Integer>, Loaded<Integer>
        var caseHolder = PositionType("CaseHolder");
        foreach (var (input, json, invalidJson) in new (Dictionary<string, object?> Input, string Json, string InvalidJson)[]
        {
            (new() { ["$type"] = "WrapDir", ["H"] = new Dictionary<string, object?> { ["$type"] = "North" } },
                """{"$type":"WrapDir","H":{"$type":"North"}}""",
                """{"$type":"WrapDir","H":null}"""),
            (new() { ["$type"] = "WrapCounts", ["C"] = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = 1L } },
                """{"$type":"WrapCounts","C":{"$type":"Item","Count":3,"Value":1}}""",
                """{"$type":"WrapCounts","C":null}"""),
            (new() { ["$type"] = "WrapLoad", ["L"] = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 5L } } },
                """{"$type":"WrapLoad","L":{"case":"List<T>","value":[5]}}""",
                """{"$type":"WrapLoad","L":{"case":"List<T>","value":["x"]}}"""),
        })
        {
            var parsed = Parse(caseHolder, input);
            AssertWireRoundTrip(caseHolder, parsed, json);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(invalidJson, caseHolder));
        }

        // Generic inline union holding Dir, Counts<T>, Loaded<T> — in a Trulic field and as concrete case records
        var genericCaseBox = PositionType("GenericCaseBox");
        foreach (var (input, json, invalidJson) in new (Dictionary<string, object?> Input, string Json, string InvalidJson)[]
        {
            (new() { ["Hold"] = new Dictionary<string, object?> { ["$type"] = "WrapDir", ["H"] = new Dictionary<string, object?> { ["$type"] = "North" }, ["V"] = 1L } },
                """{"Hold":{"$type":"WrapDir","H":{"$type":"North"},"V":1}}""",
                """{"Hold":{"$type":"WrapDir","H":null,"V":1}}"""),
            (new() { ["Hold"] = new Dictionary<string, object?> { ["$type"] = "WrapCounts", ["C"] = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = 1L } } },
                """{"Hold":{"$type":"WrapCounts","C":{"$type":"Item","Count":3,"Value":1}}}""",
                """{"Hold":{"$type":"WrapCounts","C":null}}"""),
            (new() { ["Hold"] = new Dictionary<string, object?> { ["$type"] = "WrapLoad", ["L"] = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 5L } } } },
                """{"Hold":{"$type":"WrapLoad","L":{"case":"List<T>","value":[5]}}}""",
                """{"Hold":{"$type":"WrapLoad","L":{"case":"List<T>","value":["x"]}}}"""),
        })
        {
            var parsed = Parse(genericCaseBox, input);
            AssertWireRoundTrip(genericCaseBox, parsed, json);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(invalidJson, genericCaseBox));
        }

        var wrapCountsCase = PositionType("GenericCaseHolder`1+Variants+WrapCounts").MakeGenericType(typeof(long));
        const string wrapCountsCaseJson = """{"C":{"$type":"Item","Count":3,"Value":1}}""";
        var readWrapCountsCase = JsonSerializer.Deserialize(wrapCountsCaseJson, wrapCountsCase);
        Assert.NotNull(readWrapCountsCase);
        Assert.Equal(wrapCountsCaseJson, JsonSerializer.Serialize(readWrapCountsCase, wrapCountsCase));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"C":null}""", wrapCountsCase));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"C":{"$type":"Item","Count":"x","Value":1}}""", wrapCountsCase));

        var wrapLoadCase = PositionType("GenericCaseHolder`1+Variants+WrapLoad").MakeGenericType(typeof(long));
        const string wrapLoadCaseJson = """{"L":{"case":"List<T>","value":[5]}}""";
        var readWrapLoadCase = JsonSerializer.Deserialize(wrapLoadCaseJson, wrapLoadCase);
        Assert.NotNull(readWrapLoadCase);
        Assert.Equal(wrapLoadCaseJson, JsonSerializer.Serialize(readWrapLoadCase, wrapLoadCase, Unescaped));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"L":null}""", wrapLoadCase));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"L":{"case":"List<T>","value":["x"]}}""", wrapLoadCase));

        var wrapDirCase = PositionType("GenericCaseHolder`1+Variants+WrapDir").MakeGenericType(typeof(long));
        const string wrapDirCaseJson = """{"H":{"$type":"North"},"V":1}""";
        var readWrapDirCase = JsonSerializer.Deserialize(wrapDirCaseJson, wrapDirCase);
        Assert.NotNull(readWrapDirCase);
        Assert.Equal(wrapDirCaseJson, JsonSerializer.Serialize(readWrapDirCase, wrapDirCase));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"H":null,"V":1}""", wrapDirCase));

        // Type-case union holding Dir, Counts<Integer>, Loaded<Integer>
        var taggedHolder = PositionType("TaggedHolder");
        foreach (var (input, json, invalidJson) in new (Dictionary<string, object?> Input, string Json, string InvalidJson)[]
        {
            (new() { ["case"] = "Dir", ["value"] = new Dictionary<string, object?> { ["$type"] = "North" } },
                """{"case":"Dir","value":{"$type":"North"}}""",
                """{"case":"Dir","value":null}"""),
            (new() { ["case"] = "Counts<Integer>", ["value"] = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = 1L } },
                """{"case":"Counts<Integer>","value":{"$type":"Item","Count":3,"Value":1}}""",
                """{"case":"Counts<Integer>","value":{"$type":"Item","Count":"x","Value":1}}"""),
            (new() { ["case"] = "Loaded<Integer>", ["value"] = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 5L } } },
                """{"case":"Loaded<Integer>","value":{"case":"List<T>","value":[5]}}""",
                """{"case":"Loaded<Integer>","value":{"case":"List<T>","value":["x"]}}"""),
        })
        {
            var parsed = Parse(taggedHolder, input);
            AssertWireRoundTrip(taggedHolder, parsed, json);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(invalidJson, taggedHolder));
        }
    }

    [Fact]
    public void HostPositionsAndOpaqueArguments_KeepHostNullBehavior()
    {
        var dirType = PositionType("Dir");

        // Root null read and write for a non-generic inline union
        Assert.Null(JsonSerializer.Deserialize("null", dirType));
        Assert.Equal("null", JsonSerializer.Serialize((object?)null, dirType));

        // Nullable host DTO property read and write
        var dtoType = typeof(HostNullableDto<>).MakeGenericType(dirType);
        var readDto = JsonSerializer.Deserialize("""{"Heading":null}""", dtoType);
        Assert.NotNull(readDto);
        Assert.Null(dtoType.GetProperty("Heading")!.GetValue(readDto));
        var writtenDto = JsonSerializer.Serialize(Activator.CreateInstance(dtoType, [null]), dtoType);
        Assert.Equal("""{"Heading":null}""", writtenDto);

        // Host List element read and write
        var listType = typeof(List<>).MakeGenericType(dirType);
        var readList = (System.Collections.IList)JsonSerializer.Deserialize("[null]", listType)!;
        Assert.Single(readList);
        Assert.Null(readList[0]);
        var hostList = (System.Collections.IList)Activator.CreateInstance(listType)!;
        hostList.Add(null);
        Assert.Equal("[null]", JsonSerializer.Serialize(hostList, listType));

        // Required Trulic fields refuse null (#1645), while host DTO members keep host null rules.
        var holderOfString = PositionType("Holder`1").MakeGenericType(typeof(string));
        var badHolder = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Item":null}""", holderOfString));
        Assert.Equal("$.Item", badHolder.Path);

        var holderOfHostDto = PositionType("Holder`1").MakeGenericType(dtoType);
        var readHostHolder = JsonSerializer.Deserialize("""{"Item":{"Heading":null}}""", holderOfHostDto);
        Assert.NotNull(readHostHolder);
        Assert.Null(dtoType.GetProperty("Heading")!.GetValue(holderOfHostDto.GetProperty("Item")!.GetValue(readHostHolder)!));
        Assert.Equal("""{"Item":{"Heading":null}}""", JsonSerializer.Serialize(readHostHolder, holderOfHostDto));

        var wrapDirOfString = PositionType("GenericCaseHolder`1+Variants+WrapDir").MakeGenericType(typeof(string));
        var badCase = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"H":{"$type":"North"},"V":null}""", wrapDirOfString));
        Assert.Equal("$.V", badCase.Path);
    }

    [Fact]
    public void RecordTypeArgument_RefusesInvalidRecordAtEveryPosition()
    {
        var validLine = new Dictionary<string, object?> { ["Qty"] = 7L };
        var missingQty = new Dictionary<string, object?>();
        var loadValidList = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { validLine } };
        var loadMissingList = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { missingQty } };
        var loadValidLine = new Dictionary<string, object?> { ["case"] = "Line", ["value"] = new Dictionary<string, object?> { ["Qty"] = 9L } };

        foreach (var (name, input, missing, json, invalidJson) in new
            (string, Dictionary<string, object?>, Dictionary<string, object?>?, string, string)[]
        {
            ("RecordArgument", new() { ["Hold"] = loadValidList }, new() { ["Hold"] = loadMissingList },
                """{"Hold":{"case":"List<T>","value":[{"Qty":7}]}}""",
                """{"Hold":{"case":"List<T>","value":[{}]}}"""),
            ("RecordArgumentList", new() { ["Holds"] = new object?[] { loadValidList } },
                new() { ["Holds"] = new object?[] { loadMissingList } },
                """{"Holds":[{"case":"List<T>","value":[{"Qty":7}]}]}""",
                """{"Holds":[{"case":"List<T>","value":[{}]}]}"""),
            ("RecordArgumentOption", new() { ["Hold"] = loadValidList }, new() { ["Hold"] = loadMissingList },
                """{"Hold":{"case":"List<T>","value":[{"Qty":7}]}}""",
                """{"Hold":{"case":"List<T>","value":[{}]}}"""),
            ("RecordArgumentMap", new() { ["Holds"] = new Dictionary<string, object?> { ["k"] = loadValidList } },
                new() { ["Holds"] = new Dictionary<string, object?> { ["k"] = loadMissingList } },
                """{"Holds":{"k":{"case":"List<T>","value":[{"Qty":7}]}}}""",
                """{"Holds":{"k":{"case":"List<T>","value":[{}]}}}"""),
            ("RecordArgumentBox", new() { ["Hold"] = new Dictionary<string, object?> { ["V"] = loadValidList } },
                new() { ["Hold"] = new Dictionary<string, object?> { ["V"] = loadMissingList } },
                """{"Hold":{"V":{"case":"List<T>","value":[{"Qty":7}]}}}""",
                """{"Hold":{"V":{"case":"List<T>","value":[{}]}}}"""),
            ("RecordArgumentCase", new() { ["$type"] = "Wrap", ["L"] = loadValidList }, null,
                """{"$type":"Wrap","L":{"case":"List<T>","value":[{"Qty":7}]}}""",
                """{"$type":"Wrap","L":{"case":"List<T>","value":[{}]}}"""),
            ("RecordArgumentTagged", new() { ["case"] = "Loaded<Line>", ["value"] = loadValidList }, null,
                """{"case":"Loaded<Line>","value":{"case":"List<T>","value":[{"Qty":7}]}}""",
                """{"case":"Loaded<Line>","value":{"case":"List<T>","value":[{}]}}"""),
            ("RecordArgumentGenericCase",
                new() { ["Hold"] = new Dictionary<string, object?> { ["$type"] = "WrapLoad", ["L"] = loadValidList } }, null,
                """{"Hold":{"$type":"WrapLoad","L":{"case":"List<T>","value":[{"Qty":7}]}}}""",
                """{"Hold":{"$type":"WrapLoad","L":{"case":"List<T>","value":[{}]}}}"""),
        })
        {
            var type = PositionType(name);
            AssertWireRoundTrip(type, Parse(type, input), json);
            if (missing is not null)
                AssertParseFails(type, missing);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(invalidJson, type));
        }

        var recordArg = PositionType("RecordArgument");
        AssertWireRoundTrip(recordArg, Parse(recordArg, new Dictionary<string, object?> { ["Hold"] = loadValidLine }),
            """{"Hold":{"case":"Line","value":{"Qty":9}}}""");
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", recordArg));

        var recordArgOpt = PositionType("RecordArgumentOption");
        Assert.Equal(Parse(recordArgOpt, new Dictionary<string, object?> { ["Hold"] = null }),
            JsonSerializer.Deserialize("""{"Hold":null}""", recordArgOpt));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":{"V":null}}""", PositionType("RecordArgumentBox")));

        var genericRecordLone = PositionType("GenericRecordLone");
        var countsLineValid = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = validLine };
        var countsLineMissing = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = missingQty };
        AssertWireRoundTrip(genericRecordLone,
            Parse(genericRecordLone, new Dictionary<string, object?> { ["Hold"] = countsLineValid }),
            """{"Hold":{"$type":"Item","Count":3,"Value":{"Qty":7}}}""");
        AssertParseFails(genericRecordLone, new Dictionary<string, object?> { ["Hold"] = countsLineMissing });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"$type":"Item","Count":3,"Value":{}}}""", genericRecordLone));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", genericRecordLone));

        var concreteCaseWrap = PositionType("ConcreteRecordCase`1+Variants+Wrap").MakeGenericType(typeof(long));
        const string concreteWrapJson = """{"L":{"case":"List<T>","value":[{"Qty":7}]},"V":1}""";
        var readConcreteWrap = JsonSerializer.Deserialize(concreteWrapJson, concreteCaseWrap);
        Assert.NotNull(readConcreteWrap);
        Assert.Equal(concreteWrapJson, JsonSerializer.Serialize(readConcreteWrap, concreteCaseWrap, Unescaped));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"L":{"case":"List<T>","value":[{}]},"V":1}""", concreteCaseWrap));
    }

    [Fact]
    public void NestedGenericRecordOfPlainInlineUnion_KeepsHostPolicies()
    {
        var nestedEnvelope = ControlRouteType("NestedEnvelope");
        var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        const string camelJson = """{"boxed":{"v":{"$type":"South","Steps":5},"count":8}}""";
        var readCamel = JsonSerializer.Deserialize(camelJson, nestedEnvelope, camel);
        Assert.NotNull(readCamel);
        Assert.Equal(camelJson, JsonSerializer.Serialize(readCamel, nestedEnvelope, camel));
        Assert.Equal(readCamel, JsonSerializer.Deserialize(camelJson, nestedEnvelope, camel));

        var writeAsString = new JsonSerializerOptions { NumberHandling = JsonNumberHandling.WriteAsString };
        const string numberedInput = """{"Boxed":{"V":{"$type":"South","Steps":5},"Count":8}}""";
        const string numberedOutput = """{"Boxed":{"V":{"$type":"South","Steps":5},"Count":"8"}}""";
        var readNumbered = JsonSerializer.Deserialize(numberedInput, nestedEnvelope, writeAsString);
        Assert.NotNull(readNumbered);
        Assert.Equal(numberedOutput, JsonSerializer.Serialize(readNumbered, nestedEnvelope, writeAsString));
    }

    [Fact]
    public void PlainInlineUnionField_KeepsHostOptionsConverterWhileRefusingNull()
    {
        var envelope = ControlRouteType("Envelope");
        var direction = ControlRouteType("Direction");
        var directionNorth = direction.GetField("North", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var hostConverter = (JsonConverter)Activator.CreateInstance(
            typeof(HostSingleTokenConverter<>).MakeGenericType(direction), "N", directionNorth)!;
        var customOptions = new JsonSerializerOptions { Converters = { hostConverter } };
        const string customJson = """{"Heading":"N"}""";
        var readCustom = JsonSerializer.Deserialize(customJson, envelope, customOptions);
        Assert.NotNull(readCustom);
        Assert.Equal(customJson, JsonSerializer.Serialize(readCustom, envelope, customOptions));
        Assert.Equal(readCustom, JsonSerializer.Deserialize(customJson, envelope, customOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Heading":null}""", envelope, customOptions));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Heading":null}""", envelope));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(Activator.CreateInstance(envelope, [null]), envelope));
        const string defaultJson = """{"Heading":{"$type":"North"}}""";
        var readDefault = JsonSerializer.Deserialize(defaultJson, envelope);
        Assert.NotNull(readDefault);
        Assert.Equal(defaultJson, JsonSerializer.Serialize(readDefault, envelope));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Heading":{"$type":"Bad"}}""", envelope));
    }

    [Fact]
    public void PlainInlineUnionAliasField_MatchesBoundaryParserForm()
    {
        var aliasEnvelope = ControlRouteType("AliasEnvelope");
        const string aliasJson = """{"Heading":{"$type":"North"}}""";
        var readAlias = JsonSerializer.Deserialize(aliasJson, aliasEnvelope);
        Assert.NotNull(readAlias);
        Assert.Equal(aliasJson, JsonSerializer.Serialize(readAlias, aliasEnvelope));
        Assert.Equal(readAlias, JsonSerializer.Deserialize(aliasJson, aliasEnvelope));

        var directionAlias = ControlRouteType("DirectionAlias");
        var parsedAliasResult = directionAlias.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, [typeof(object)])!
            .Invoke(null, [JsonSerializer.Deserialize<JsonElement>("""{"$type":"North"}""")])!;
        Assert.True((bool)parsedAliasResult.GetType().GetProperty("IsSuccess")!.GetValue(parsedAliasResult)!);
        var aliasValue = parsedAliasResult.GetType().GetProperty("Value")!.GetValue(parsedAliasResult)!;
        Assert.Equal(aliasJson, JsonSerializer.Serialize(Activator.CreateInstance(aliasEnvelope, aliasValue), aliasEnvelope));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Heading":{"Value":{"$type":"North"}}}""", aliasEnvelope));
    }

    [Fact]
    public void PlainInlineUnionFields_PreserveJsonExceptionPathAndHostConverters()
    {
        var duo = ControlRouteType("Duo");
        var direction = ControlRouteType("Direction");
        var directionNorth = direction.GetField("North", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;

        const string validDuoJson = """{"First":{"$type":"North"},"Second":{"$type":"South","Steps":5}}""";
        var readDuo = JsonSerializer.Deserialize(validDuoJson, duo);
        Assert.NotNull(readDuo);
        Assert.Equal(validDuoJson, JsonSerializer.Serialize(readDuo, duo));

        var badFirst = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"First":{"$type":"Bad"},"Second":{"$type":"North"}}""", duo));
        Assert.Equal("$.First", badFirst.Path);

        var badSecond = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"First":{"$type":"North"},"Second":{"$type":"Bad"}}""", duo));
        Assert.Equal("$.Second", badSecond.Path);

        var nullFirst = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"First":null,"Second":{"$type":"North"}}""", duo));
        Assert.Equal("$.First", nullFirst.Path);

        var nullSecond = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"First":{"$type":"North"},"Second":null}""", duo));
        Assert.Equal("$.Second", nullSecond.Path);

        var directionSouth = Activator.CreateInstance(ControlRouteType("Direction+Variants+South"), 5L)!;
        var duoWithSouthSecond = Activator.CreateInstance(duo, directionNorth, directionSouth)!;

        // Typed, factory, boxed JsonConverter<object>, and boxed factory converters all preserve field paths on read & write.
        var typedConverter = (JsonConverter)Activator.CreateInstance(
            typeof(HostSingleTokenConverter<>).MakeGenericType(direction), "N", directionNorth)!;
        var hostConverters = new JsonConverter[]
        {
            typedConverter,
            new HostConverterFactory(direction, () => (JsonConverter)Activator.CreateInstance(
                typeof(HostSingleTokenConverter<>).MakeGenericType(direction), "N", directionNorth)!),
            new HostObjectTokenConverter(direction, "N", directionNorth),
            new HostConverterFactory(direction, () => new HostObjectTokenConverter(direction, "N", directionNorth)),
        };

        const string customDuoJson = """{"First":"N","Second":"N"}""";
        foreach (var hostConverter in hostConverters)
        {
            var customOptions = new JsonSerializerOptions { Converters = { hostConverter } };
            var readCustomDuo = JsonSerializer.Deserialize(customDuoJson, duo, customOptions);
            Assert.NotNull(readCustomDuo);
            Assert.Equal(customDuoJson, JsonSerializer.Serialize(readCustomDuo, duo, customOptions));

            var badReadSecond = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
                """{"First":"N","Second":"X"}""", duo, customOptions));
            Assert.Equal("$.Second", badReadSecond.Path);

            var badWriteSecond = Assert.Throws<JsonException>(() => JsonSerializer.Serialize(
                duoWithSouthSecond, duo, customOptions));
            Assert.Equal("$.Second", badWriteSecond.Path);

            var nullTokenSecond = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
                """{"First":"N","Second":null}""", duo, customOptions));
            Assert.Equal("$.Second", nullTokenSecond.Path);

            var nullResultSecond = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
                """{"First":"N","Second":"null-result"}""", duo, customOptions));
            Assert.Equal("$.Second", nullResultSecond.Path);
        }
    }

    private static Type ControlRouteType(string name) =>
        ControlRoutesFixture.Value.GetType("Probe.ControlsR2." + name, throwOnError: true)!;

    private sealed class HostSingleTokenConverter<T>(string token, T instance) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString() switch
            {
                var s when s == token => instance,
                "null-result" => default!,
                _ => throw new JsonException("unexpected token"),
            };

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
        {
            if (!Equals(value, instance))
                throw new JsonException("unexpected value");
            writer.WriteStringValue(token);
        }
    }

    private sealed class HostObjectTokenConverter(Type targetType, string token, object instance) : JsonConverter<object>
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == targetType;

        public override object Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetString() switch
            {
                var s when s == token => instance,
                "null-result" => null!,
                _ => throw new JsonException("unexpected token"),
            };

        public override void Write(Utf8JsonWriter writer, object value, JsonSerializerOptions options)
        {
            if (!Equals(value, instance))
                throw new JsonException("unexpected value");
            writer.WriteStringValue(token);
        }
    }

    private sealed class HostConverterFactory(Type targetType, Func<JsonConverter> create) : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == targetType;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) => create();
    }

    private sealed record HostNullableDto<T>(T? Heading);

    private sealed class HostNullMarkerConverter : JsonConverter<string?>
    {
        public override bool HandleNull => true;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? "host-null" : reader.GetString();

        public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value ?? "host-null");
    }

    private static Type PositionType(string name) =>
        PositionsFixture.Value.GetType("Probe.UnionJson." + name, throwOnError: true)!;

    private static readonly Func<object?, string, bool, ParseResult<long>> ParseLong = (raw, path, _) =>
        TrulicParseSupport.TryLong(raw, out var value)
            ? ParseResult.Success(value)
            : ParseResult.Failure<long>(new ParseError(path, "InvalidFormat"));

    private static object Parse(Type type, IReadOnlyDictionary<string, object?> input, params object[] elementParsers)
    {
        var result = InvokeParse(type, input, elementParsers);
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!,
            $"Expected {type.Name}.Parse to succeed.");
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    private static void AssertParseFails(Type type, IReadOnlyDictionary<string, object?> input, params object[] elementParsers)
    {
        var result = InvokeParse(type, input, elementParsers);
        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!,
            $"Expected {type.Name}.Parse to fail.");
    }

    private static object InvokeParse(Type type, IReadOnlyDictionary<string, object?> input, object[] elementParsers) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(m => m.Name == "Parse" && m.GetParameters().Length == 1 + elementParsers.Length && m.GetParameters()[0].ParameterType == typeof(object))
            .Invoke(null, [input, .. elementParsers])!;

    private static void AssertWireRoundTrip(Type type, object parsed, string json)
    {
        Assert.Equal(json, JsonSerializer.Serialize(parsed, type, Unescaped));
        var read = JsonSerializer.Deserialize(json, type);
        Assert.Equal(parsed, read);
        Assert.Equal(json, JsonSerializer.Serialize(read, type, Unescaped));
    }

    private const string PositionsModule = """
        module Probe.UnionJson

        union Counts<T> {
          Item(Count: Option<Integer>, Value: T)
        }

        union Names<T> {
          Item(Names: List<String>, Value: T)
        }

        union Scores<T> {
          Item(Scores: Map<String, Integer>, Value: T)
        }

        union Dir {
          North
          South(Steps: Integer)
        }

        shape Line {
          Qty: Integer
        }

        union Loaded<T>(List<T>, Line)

        union Mixed<T>(List<T>, Line) {
          Empty
          Note(Count: Option<Integer>, Value: T)
        }

        union Dual<A, B> {
          Both(First: A, Second: B, Count: Option<Integer>)
        }

        union Either<A, B>(List<A>, Map<String, B>)

        shape Lone {
          Heading: Dir
        }

        shape GenericLone {
          Hold: Counts<Integer>
        }

        shape Direct {
          Hold: Loaded<Integer>
        }

        shape DirectMixed {
          Hold: Mixed<Integer>
        }

        shape DirectEither {
          Hold: Either<Integer, Line>
        }

        shape DirectDual {
          Hold: Dual<Integer, String>
        }

        shape ListHolder {
          Dirs: List<Dir>
          Counts: List<Counts<Integer>>
          Loads: List<Loaded<Integer>>
        }

        shape OptionHolder {
          Dir: Option<Dir>
          Counts: Option<Counts<Integer>>
          Load: Option<Loaded<Integer>>
        }

        shape MapHolder {
          Dirs: Map<String, Dir>
          Counts: Map<String, Counts<Integer>>
          Loads: Map<String, Loaded<Integer>>
        }

        shape Holder<T> {
          Item: T
        }

        shape Box<T> {
          V: T
        }

        shape BoxHolder {
          DirBox: Box<Dir>
          CountsBox: Box<Counts<Integer>>
          LoadBox: Box<Loaded<Integer>>
        }

        union CaseHolder {
          WrapDir(H: Dir)
          WrapCounts(C: Counts<Integer>)
          WrapLoad(L: Loaded<Integer>)
        }

        union GenericCaseHolder<T> {
          WrapDir(H: Dir, V: T)
          WrapCounts(C: Counts<T>)
          WrapLoad(L: Loaded<T>)
        }

        shape GenericCaseBox {
          Hold: GenericCaseHolder<Integer>
        }

        union Timed<T> {
          At(When: T)
        }

        shape TimedLone {
          Event: Timed<Instant>
        }

        union TaggedHolder(Dir, Counts<Integer>, Loaded<Integer>)

        shape RecordArgument {
          Hold: Loaded<Line>
        }

        shape GenericRecordLone {
          Hold: Counts<Line>
        }

        shape RecordArgumentList {
          Holds: List<Loaded<Line>>
        }

        shape RecordArgumentOption {
          Hold: Option<Loaded<Line>>
        }

        shape RecordArgumentMap {
          Holds: Map<String, Loaded<Line>>
        }

        shape RecordArgumentBox {
          Hold: Box<Loaded<Line>>
        }

        union RecordArgumentCase {
          Wrap(L: Loaded<Line>)
        }

        union RecordArgumentTagged(Loaded<Line>)

        shape RecordArgumentGenericCase {
          Hold: GenericCaseHolder<Line>
        }

        union ConcreteRecordCase<T> {
          Wrap(L: Loaded<Line>, V: T)
        }
        """;

    private const string ControlRoutesModule = """
        module Probe.ControlsR2

        union Direction {
          North
          South(Steps: Integer)
        }

        shape Envelope {
          Heading: Direction
        }

        shape Duo {
          First: Direction
          Second: Direction
        }

        shape BoxR2<T> {
          V: T
          Count: Integer
        }

        shape NestedEnvelope {
          Boxed: BoxR2<Direction>
        }

        type DirectionAlias: Direction

        shape AliasEnvelope {
          Heading: DirectionAlias
        }
        """;
}
