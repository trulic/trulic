using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

public class UnionJsonRoundTripTests
{
    private static readonly Lazy<Assembly> Probe1588Fixture = new(() => TimeTextJsonBoundaryGridTests.Compile(Probe1588Module));
    private static readonly Lazy<Assembly> PositionsFixture = new(() => TimeTextJsonBoundaryGridTests.Compile(PositionsModule));
    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [Fact]
    public void ProbeModules_PassSemanticAnalysis()
    {
        foreach (var source in new[] { Probe1588Module, PositionsModule })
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
            json.Replace("""{"$type":"North"}""", "null", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("""{"$type":"Item","Count":3,"Value":1}""", "null", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("\"Count\":3", "\"Count\":\"x\"", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("""{"case":"List<T>","value":[5]}""", "null", StringComparison.Ordinal), boxHolder));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            json.Replace("[5]", """["x"]""", StringComparison.Ordinal), boxHolder));

        // Standalone Box<Dir>, Box<Counts<Integer>>, Box<Loaded<Integer>>
        var boxDef = PositionType("Box`1");
        var dirType = PositionType("Dir");
        var boxDir = boxDef.MakeGenericType(dirType);
        const string boxDirJson = """{"V":{"$type":"North"}}""";
        var readBoxDir = JsonSerializer.Deserialize(boxDirJson, boxDir);
        Assert.NotNull(readBoxDir);
        Assert.Equal(boxDirJson, JsonSerializer.Serialize(readBoxDir, boxDir));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":null}""", boxDir));

        var countsInt = PositionType("Counts`1").MakeGenericType(typeof(long));
        var boxCounts = boxDef.MakeGenericType(countsInt);
        const string boxCountsJson = """{"V":{"$type":"Item","Count":3,"Value":1}}""";
        var readBoxCounts = JsonSerializer.Deserialize(boxCountsJson, boxCounts);
        Assert.NotNull(readBoxCounts);
        Assert.Equal(boxCountsJson, JsonSerializer.Serialize(readBoxCounts, boxCounts));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":null}""", boxCounts));

        var loadedInt = PositionType("Loaded`1").MakeGenericType(typeof(long));
        var boxLoaded = boxDef.MakeGenericType(loadedInt);
        const string boxLoadedJson = """{"V":{"case":"List<T>","value":[5]}}""";
        var readBoxLoaded = JsonSerializer.Deserialize(boxLoadedJson, boxLoaded);
        Assert.NotNull(readBoxLoaded);
        Assert.Equal(boxLoadedJson, JsonSerializer.Serialize(readBoxLoaded, boxLoaded, Unescaped));
        Assert.Equal(readBoxLoaded, JsonSerializer.Deserialize(boxLoadedJson, boxLoaded));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":null}""", boxLoaded));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"V":{"case":"List<T>","value":["x"]}}""", boxLoaded));

        // Generic union case passthrough field holding an inline union refuses null too.
        var countsOfDirItem = PositionType("Counts`1+Variants+Item").MakeGenericType(dirType);
        const string countsOfDirJson = """{"Count":3,"Value":{"$type":"North"}}""";
        var readCountsOfDir = JsonSerializer.Deserialize(countsOfDirJson, countsOfDirItem);
        Assert.NotNull(readCountsOfDir);
        Assert.Equal(countsOfDirJson, JsonSerializer.Serialize(readCountsOfDir, countsOfDirItem));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"Count":3,"Value":null}""", countsOfDirItem));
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

        // Generic inline union holding Dir, Counts<T>, Loaded<T> — both as union and as concrete case records
        var genericCaseHolder = PositionType("GenericCaseHolder`1").MakeGenericType(typeof(long));
        foreach (var (input, json, invalidJson) in new (Dictionary<string, object?> Input, string Json, string InvalidJson)[]
        {
            (new() { ["$type"] = "WrapDir", ["H"] = new Dictionary<string, object?> { ["$type"] = "North" }, ["V"] = 1L },
                """{"$type":"WrapDir","H":{"$type":"North"},"V":1}""",
                """{"$type":"WrapDir","H":null,"V":1}"""),
            (new() { ["$type"] = "WrapCounts", ["C"] = new Dictionary<string, object?> { ["$type"] = "Item", ["Count"] = 3L, ["Value"] = 1L } },
                """{"$type":"WrapCounts","C":{"$type":"Item","Count":3,"Value":1}}""",
                """{"$type":"WrapCounts","C":null}"""),
            (new() { ["$type"] = "WrapLoad", ["L"] = new Dictionary<string, object?> { ["case"] = "List<T>", ["value"] = new object?[] { 5L } } },
                """{"$type":"WrapLoad","L":{"case":"List<T>","value":[5]}}""",
                """{"$type":"WrapLoad","L":{"case":"List<T>","value":["x"]}}"""),
        })
        {
            var parsed = ParseGeneric(genericCaseHolder, input, ParseLong);
            Assert.Equal(json, JsonSerializer.Serialize(parsed, genericCaseHolder, Unescaped));
            var read = JsonSerializer.Deserialize(json, genericCaseHolder);
            Assert.Equal(parsed, read);
            Assert.Equal(json, JsonSerializer.Serialize(read, genericCaseHolder, Unescaped));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(invalidJson, genericCaseHolder));
        }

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

        union Timed<T> {
          At(When: T)
        }

        shape TimedLone {
          Event: Timed<Instant>
        }

        union TaggedHolder(Dir, Counts<Integer>, Loaded<Integer>)
        """;
}
