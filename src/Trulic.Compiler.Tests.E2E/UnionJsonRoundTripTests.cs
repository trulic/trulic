using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

public class UnionJsonRoundTripTests
{
    private static readonly Lazy<Assembly> Probe1588Fixture = new(() => TimeTextJsonBoundaryGridTests.Compile(Probe1588Module));
    private static readonly Lazy<Assembly> PositionsFixture = new(() => TimeTextJsonBoundaryGridTests.Compile(PositionsModule));
    private static readonly Lazy<Assembly> ControlFixture = new(() => TimeTextJsonBoundaryGridTests.Compile(ControlModule));
    private static readonly Lazy<Assembly> ControlRoutesFixture = new(() => TimeTextJsonBoundaryGridTests.Compile(ControlRoutesModule));
    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public void ProbeModules_PassSemanticAnalysis()
    {
        foreach (var source in new[] { Probe1588Module, PositionsModule, ControlModule, ControlRoutesModule })
        {
            var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
            var errors = analysis.Diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error
                    && d.Code != DiagnosticCodes.MissingHappyPathVerification)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            Assert.True(errors.Count == 0, "Semantic analysis rejected probe module:\n" + string.Join("\n", errors));
        }
    }

    [Fact]
    public void C1_ConcreteContainerCaseFields_RoundTripAndMatchParse()
    {
        var countsUnion = Probe1588Type("Counts`1").MakeGenericType(typeof(long));
        var countsItem = Probe1588Type("Counts`1+Variants+Item").MakeGenericType(typeof(long));
        var parsedCounts = ParseGeneric(countsUnion, new Dictionary<string, object?>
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

        var parsedNoneCounts = ParseGeneric(countsUnion, new Dictionary<string, object?>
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

        var namesUnion = Probe1588Type("Names`1").MakeGenericType(typeof(long));
        var namesItem = Probe1588Type("Names`1+Variants+Item").MakeGenericType(typeof(long));
        var parsedNames = ParseGeneric(namesUnion, new Dictionary<string, object?>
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
        var parsedScores = ParseGeneric(scoresUnion, new Dictionary<string, object?>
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
    public void C2_RequiredInlineUnionFields_RefuseNullAndKeepValidAndOptionForms()
    {
        var lone = Probe1588Type("Lone");
        AssertParseFails(lone, new Dictionary<string, object?> { ["Heading"] = null });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Heading":null}""", lone));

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
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", genericLone));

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

        // Inline union holding a time scalar gets a field converter; null must still fail.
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
    public void C3_GenericTypeCaseUnion_RoundTripsTaggedFormForEveryCase()
    {
        var direct = Probe1588Type("Direct");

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
    public void C3_MixedAndMultiParamGenericUnions_RoundTripAndRefuseInvalidInput()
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
    public void C4_ContainerPositions_ListOptionMap_RoundTripAndRefuseInvalidInput()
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
        Assert.Equal(listJson, JsonSerializer.Serialize(parsedList, listHolder, Unescaped));
        var readList = JsonSerializer.Deserialize(listJson, listHolder);
        Assert.Equal(parsedList, readList);
        Assert.Equal(listJson, JsonSerializer.Serialize(readList, listHolder, Unescaped));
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
        Assert.Equal(optionJson, JsonSerializer.Serialize(parsedOption, optionHolder, Unescaped));
        var readOption = JsonSerializer.Deserialize(optionJson, optionHolder);
        Assert.Equal(parsedOption, readOption);
        Assert.Equal(optionJson, JsonSerializer.Serialize(readOption, optionHolder, Unescaped));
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
        Assert.Equal(mapJson, JsonSerializer.Serialize(parsedMap, mapHolder, Unescaped));
        var readMap = JsonSerializer.Deserialize(mapJson, mapHolder);
        Assert.Equal(parsedMap, readMap);
        Assert.Equal(mapJson, JsonSerializer.Serialize(readMap, mapHolder, Unescaped));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            mapJson.Replace("""{"$type":"North"}""", "null", StringComparison.Ordinal), mapHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            mapJson.Replace("\"Count\":3", "\"Count\":\"x\"", StringComparison.Ordinal), mapHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            mapJson.Replace("[5]", """["x"]""", StringComparison.Ordinal), mapHolder));
    }

    [Fact]
    public void C4_NestedGenericRecordArgument_Box_RoundTripsAndRefusesInvalidInput()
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
        Assert.Equal(json, JsonSerializer.Serialize(parsed, boxHolder, Unescaped));
        var read = JsonSerializer.Deserialize(json, boxHolder);
        Assert.Equal(parsed, read);
        Assert.Equal(json, JsonSerializer.Serialize(read, boxHolder, Unescaped));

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
    public void C4_UnionCaseFieldPositions_RoundTripAndRefuseInvalidInput()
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
            Assert.Equal(json, JsonSerializer.Serialize(parsed, caseHolder, Unescaped));
            var read = JsonSerializer.Deserialize(json, caseHolder);
            Assert.Equal(parsed, read);
            Assert.Equal(json, JsonSerializer.Serialize(read, caseHolder, Unescaped));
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
            Assert.Equal(json, JsonSerializer.Serialize(parsed, genericCaseBox, Unescaped));
            var read = JsonSerializer.Deserialize(json, genericCaseBox);
            Assert.Equal(parsed, read);
            Assert.Equal(json, JsonSerializer.Serialize(read, genericCaseBox, Unescaped));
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
            Assert.Equal(json, JsonSerializer.Serialize(parsed, taggedHolder, Unescaped));
            var read = JsonSerializer.Deserialize(json, taggedHolder);
            Assert.Equal(parsed, read);
            Assert.Equal(json, JsonSerializer.Serialize(read, taggedHolder, Unescaped));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(invalidJson, taggedHolder));
        }
    }

    [Fact]
    public void R1_HostPositionsAndOpaqueArguments_KeepBaseNullBehavior()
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

        // Open generic shape opaque field keeps base null behavior (Control.trulic)
        var holderOfString = ControlFixture.Value.GetType("Probe.Control.Holder`1", throwOnError: true)!
            .MakeGenericType(typeof(string));
        var readHolder = JsonSerializer.Deserialize("""{"Item":null}""", holderOfString);
        Assert.NotNull(readHolder);
        Assert.Null(holderOfString.GetProperty("Item")!.GetValue(readHolder));
        Assert.Equal("""{"Item":null}""", JsonSerializer.Serialize(readHolder, holderOfString));

        // Generic union case passthrough keeps base null behavior without invoking host HandleNull converter
        var wrapDirOfString = PositionType("GenericCaseHolder`1+Variants+WrapDir").MakeGenericType(typeof(string));
        var hostOptions = new JsonSerializerOptions { Converters = { new HostNullMarkerConverter() } };
        const string passthroughJson = """{"H":{"$type":"North"},"V":null}""";
        var readPassthrough = JsonSerializer.Deserialize(passthroughJson, wrapDirOfString, hostOptions);
        Assert.NotNull(readPassthrough);
        Assert.Null(wrapDirOfString.GetProperty("V")!.GetValue(readPassthrough));
        Assert.Equal(passthroughJson, JsonSerializer.Serialize(readPassthrough, wrapDirOfString, hostOptions));
    }

    [Fact]
    public void R2_RecordTypeArgument_LoadedOfLine_RefusesInvalidRecordAtEveryC4Position()
    {
        var validLine = new Dictionary<string, object?> { ["Qty"] = 7L };
        var missingQty = new Dictionary<string, object?>();
        var loadValidList = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { validLine } };
        var loadMissingList = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { missingQty } };
        var loadValidLine = new Dictionary<string, object?> { ["case"] = "Line", ["value"] = new Dictionary<string, object?> { ["Qty"] = 9L } };

        // Direct field: Hold: Loaded<Line>
        var recordArg = PositionType("RecordArgument");
        foreach (var (input, json) in new (Dictionary<string, object?> Input, string Json)[]
        {
            (new() { ["Hold"] = loadValidList }, """{"Hold":{"case":"List<T>","value":[{"Qty":7}]}}"""),
            (new() { ["Hold"] = loadValidLine }, """{"Hold":{"case":"Line","value":{"Qty":9}}}"""),
        })
        {
            var parsed = Parse(recordArg, input);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, recordArg, Unescaped));
            var read = JsonSerializer.Deserialize(json, recordArg);
            Assert.Equal(parsed, read);
            Assert.Equal(json, JsonSerializer.Serialize(read, recordArg, Unescaped));
        }
        AssertParseFails(recordArg, new Dictionary<string, object?> { ["Hold"] = loadMissingList });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"case":"List<T>","value":[{}]}}""", recordArg));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", recordArg));

        // Direct field: Hold: Counts<Line> (generic inline union with record type argument)
        var genericRecordLone = PositionType("GenericRecordLone");
        var countsLineValid = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = validLine };
        var countsLineMissing = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = missingQty };
        var parsedCountsLine = Parse(genericRecordLone, new Dictionary<string, object?> { ["Hold"] = countsLineValid });
        const string countsLineJson = """{"Hold":{"$type":"Item","Count":3,"Value":{"Qty":7}}}""";
        Assert.Equal(countsLineJson, JsonSerializer.Serialize(parsedCountsLine, genericRecordLone));
        Assert.Equal(parsedCountsLine, JsonSerializer.Deserialize(countsLineJson, genericRecordLone));
        AssertParseFails(genericRecordLone, new Dictionary<string, object?> { ["Hold"] = countsLineMissing });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"$type":"Item","Count":3,"Value":{}}}""", genericRecordLone));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":null}""", genericRecordLone));

        // List element: Holds: List<Loaded<Line>>
        var recordArgList = PositionType("RecordArgumentList");
        var parsedList = Parse(recordArgList, new Dictionary<string, object?> { ["Holds"] = new object?[] { loadValidList } });
        const string listJson = """{"Holds":[{"case":"List<T>","value":[{"Qty":7}]}]}""";
        Assert.Equal(listJson, JsonSerializer.Serialize(parsedList, recordArgList, Unescaped));
        Assert.Equal(parsedList, JsonSerializer.Deserialize(listJson, recordArgList));
        AssertParseFails(recordArgList, new Dictionary<string, object?> { ["Holds"] = new object?[] { loadMissingList } });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Holds":[{"case":"List<T>","value":[{}]}]}""", recordArgList));

        // Option: Hold: Option<Loaded<Line>>
        var recordArgOpt = PositionType("RecordArgumentOption");
        var parsedOpt = Parse(recordArgOpt, new Dictionary<string, object?> { ["Hold"] = loadValidList });
        const string optJson = """{"Hold":{"case":"List<T>","value":[{"Qty":7}]}}""";
        Assert.Equal(optJson, JsonSerializer.Serialize(parsedOpt, recordArgOpt, Unescaped));
        Assert.Equal(parsedOpt, JsonSerializer.Deserialize(optJson, recordArgOpt));
        Assert.Equal(Parse(recordArgOpt, new Dictionary<string, object?> { ["Hold"] = null }),
            JsonSerializer.Deserialize("""{"Hold":null}""", recordArgOpt));
        AssertParseFails(recordArgOpt, new Dictionary<string, object?> { ["Hold"] = loadMissingList });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"case":"List<T>","value":[{}]}}""", recordArgOpt));

        // Map value: Holds: Map<String, Loaded<Line>>
        var recordArgMap = PositionType("RecordArgumentMap");
        var parsedMap = Parse(recordArgMap, new Dictionary<string, object?>
        {
            ["Holds"] = new Dictionary<string, object?> { ["k"] = loadValidList },
        });
        const string mapJson = """{"Holds":{"k":{"case":"List<T>","value":[{"Qty":7}]}}}""";
        Assert.Equal(mapJson, JsonSerializer.Serialize(parsedMap, recordArgMap, Unescaped));
        Assert.Equal(parsedMap, JsonSerializer.Deserialize(mapJson, recordArgMap));
        AssertParseFails(recordArgMap, new Dictionary<string, object?>
        {
            ["Holds"] = new Dictionary<string, object?> { ["k"] = loadMissingList },
        });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Holds":{"k":{"case":"List<T>","value":[{}]}}}""", recordArgMap));

        // Nested generic record argument: Hold: Box<Loaded<Line>>
        var recordArgBox = PositionType("RecordArgumentBox");
        var parsedBox = Parse(recordArgBox, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?> { ["V"] = loadValidList },
        });
        const string boxJson = """{"Hold":{"V":{"case":"List<T>","value":[{"Qty":7}]}}}""";
        Assert.Equal(boxJson, JsonSerializer.Serialize(parsedBox, recordArgBox, Unescaped));
        Assert.Equal(parsedBox, JsonSerializer.Deserialize(boxJson, recordArgBox));
        AssertParseFails(recordArgBox, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?> { ["V"] = loadMissingList },
        });
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"V":{"case":"List<T>","value":[{}]}}}""", recordArgBox));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Hold":{"V":null}}""", recordArgBox));

        // Union case positions: non-generic inline case, tagged case, concrete field holding GenericCaseHolder<Line>,
        // and concrete Loaded<Line> field on a generic union case record
        var recordArgCase = PositionType("RecordArgumentCase");
        var parsedCase = Parse(recordArgCase, new Dictionary<string, object?> { ["$type"] = "Wrap", ["L"] = loadValidList });
        const string caseJson = """{"$type":"Wrap","L":{"case":"List<T>","value":[{"Qty":7}]}}""";
        Assert.Equal(caseJson, JsonSerializer.Serialize(parsedCase, recordArgCase, Unescaped));
        Assert.Equal(parsedCase, JsonSerializer.Deserialize(caseJson, recordArgCase));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"$type":"Wrap","L":{"case":"List<T>","value":[{}]}}""", recordArgCase));

        var recordArgTagged = PositionType("RecordArgumentTagged");
        var parsedTagged = Parse(recordArgTagged, new Dictionary<string, object?> { ["case"] = "Loaded<Line>", ["value"] = loadValidList });
        const string taggedJson = """{"case":"Loaded<Line>","value":{"case":"List<T>","value":[{"Qty":7}]}}""";
        Assert.Equal(taggedJson, JsonSerializer.Serialize(parsedTagged, recordArgTagged, Unescaped));
        Assert.Equal(parsedTagged, JsonSerializer.Deserialize(taggedJson, recordArgTagged));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"case":"Loaded<Line>","value":{"case":"List<T>","value":[{}]}}""", recordArgTagged));

        var recordArgGenericCase = PositionType("RecordArgumentGenericCase");
        var parsedGenericCase = Parse(recordArgGenericCase, new Dictionary<string, object?>
        {
            ["Hold"] = new Dictionary<string, object?> { ["$type"] = "WrapLoad", ["L"] = loadValidList },
        });
        const string genericCaseJson = """{"Hold":{"$type":"WrapLoad","L":{"case":"List<T>","value":[{"Qty":7}]}}}""";
        Assert.Equal(genericCaseJson, JsonSerializer.Serialize(parsedGenericCase, recordArgGenericCase, Unescaped));
        Assert.Equal(parsedGenericCase, JsonSerializer.Deserialize(genericCaseJson, recordArgGenericCase));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"Hold":{"$type":"WrapLoad","L":{"case":"List<T>","value":[{}]}}}""", recordArgGenericCase));

        var concreteCaseWrap = PositionType("ConcreteRecordCase`1+Variants+Wrap").MakeGenericType(typeof(long));
        const string concreteWrapJson = """{"L":{"case":"List<T>","value":[{"Qty":7}]},"V":1}""";
        var readConcreteWrap = JsonSerializer.Deserialize(concreteWrapJson, concreteCaseWrap);
        Assert.NotNull(readConcreteWrap);
        Assert.Equal(concreteWrapJson, JsonSerializer.Serialize(readConcreteWrap, concreteCaseWrap, Unescaped));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            """{"L":{"case":"List<T>","value":[{}]},"V":1}""", concreteCaseWrap));
    }

    [Fact]
    public void R4_NestedGenericRecordOfPlainInlineUnion_KeepsHostPolicies()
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
    public void R4_PlainInlineUnionField_KeepsHostOptionsConverterWhileRefusingNull()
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
    public void R4_PlainInlineUnionAliasField_KeepsBaseWrappedForm()
    {
        var aliasEnvelope = ControlRouteType("AliasEnvelope");
        const string aliasWrappedJson = """{"Heading":{"Value":{"$type":"North"}}}""";
        var readAlias = JsonSerializer.Deserialize(aliasWrappedJson, aliasEnvelope);
        Assert.NotNull(readAlias);
        Assert.Equal(aliasWrappedJson, JsonSerializer.Serialize(readAlias, aliasEnvelope));
        Assert.Equal(readAlias, JsonSerializer.Deserialize(aliasWrappedJson, aliasEnvelope));

        var directionAlias = ControlRouteType("DirectionAlias");
        var parsedAliasResult = directionAlias.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [JsonSerializer.Deserialize<JsonElement>("""{"$type":"North"}""")])!;
        Assert.True((bool)parsedAliasResult.GetType().GetProperty("IsSuccess")!.GetValue(parsedAliasResult)!);
        var aliasValue = parsedAliasResult.GetType().GetProperty("Value")!.GetValue(parsedAliasResult)!;
        Assert.Equal(aliasWrappedJson, JsonSerializer.Serialize(Activator.CreateInstance(aliasEnvelope, aliasValue), aliasEnvelope));
    }

    [Fact]
    public void R7_PlainInlineUnionFields_PreserveJsonExceptionPathAndHostConverters()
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

    private static Type Probe1588Type(string name) =>
        Probe1588Fixture.Value.GetType("Probe.Residual." + name, throwOnError: true)!;

    private static Type PositionType(string name) =>
        PositionsFixture.Value.GetType("Probe.UnionJson." + name, throwOnError: true)!;

    private static readonly Func<object?, string, bool, ParseResult<long>> ParseLong = (raw, path, _) =>
        TrulicParseSupport.TryLong(raw, out var value)
            ? ParseResult.Success(value)
            : ParseResult.Failure<long>(new ParseError(path, "InvalidFormat"));

    private static object Parse(Type type, IReadOnlyDictionary<string, object?> input)
    {
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, [input])!;
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!,
            $"Expected {type.Name}.Parse to succeed.");
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    private static object ParseGeneric(Type type, IReadOnlyDictionary<string, object?> input, params object[] elementParsers)
    {
        var args = new object[1 + elementParsers.Length];
        args[0] = input;
        Array.Copy(elementParsers, 0, args, 1, elementParsers.Length);
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, args)!;
        Assert.True((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!,
            $"Expected {type.Name}.Parse to succeed.");
        return result.GetType().GetProperty("Value")!.GetValue(result)!;
    }

    private static void AssertParseFails(Type type, IReadOnlyDictionary<string, object?> input, params object[] elementParsers)
    {
        var args = new object[1 + elementParsers.Length];
        args[0] = input;
        Array.Copy(elementParsers, 0, args, 1, elementParsers.Length);
        var result = type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!
            .Invoke(null, args)!;
        Assert.False((bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!,
            $"Expected {type.Name}.Parse to fail.");
    }

    private const string Probe1588Module = """
        module Probe.Residual

        union Counts<T> {
          Item(Count: Option<Integer>, Value: T)
        }

        union Names<T> {
          Item(Names: List<String>, Value: T)
        }

        union Dir {
          North
        }

        shape Lone {
          Heading: Dir
        }

        shape Line {
          Qty: Integer
        }

        union Loaded<T>(List<T>, Line)

        shape Direct {
          Hold: Loaded<Integer>
        }
        """;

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

    private const string ControlModule = """
        module Probe.Control

        shape Simple {
          Qty: Integer
        }

        shape Holder<T> {
          Item: T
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
