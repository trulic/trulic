using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

public class CivilTimeJsonOperationTests
{
    private static readonly Lazy<Assembly> Modern = new(() => Compile(modern: true));
    private static readonly Lazy<Assembly> Legacy = new(() => Compile(modern: false));
    private static readonly DateOnly Day = new(2026, 1, 20);
    private const string Instant = "2026-01-20T08:00:00Z";

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void MixedCivilAndInstant_UseTheModulesRule(bool modern, bool useCase)
    {
        CheckBuiltIn(modern, useCase, Day, "01/20/2026", "2026-01-20");
        CheckBuiltIn(modern, useCase, new TimeOnly(9, 30), "9:30 AM", "09:30:00");
    }

    private static void CheckBuiltIn<T>(bool modern, bool useCase, T civil, string alternate, string canonical)
        where T : struct
    {
        var type = MixedType<T>(modern, useCase);
        var options = new JsonSerializerOptions { Converters = { new MixedConverter<T>() } };
        var stock = JsonSerializer.SerializeToElement(civil).GetString()!;
        var stockKey = JsonSerializer.SerializeToElement(new Dictionary<T, int> { [civil] = 1 })
            .EnumerateObject().Single().Name;
        var expected = Json(modern ? canonical : stock, modern ? canonical : stockKey);
        var read = JsonSerializer.Deserialize(expected, type, options);
        Assert.NotNull(read);
        Assert.Equal(expected, JsonSerializer.Serialize(read, type, options));
        if (modern)
            Assert.Equal(read, JsonSerializer.Deserialize(Json(alternate, alternate), type, options));
        else
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(Json(alternate, stockKey), type, options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(Json(stock, alternate), type, options));
        }
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            Json(stock, stockKey, "2026-01-20T08:00:00"), type, options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NestedOperations_RestoreTheOuterRuleAfterSuccessAndFailure(bool outerModern)
    {
        var outer = MixedType<DateOnly>(outerModern, useCase: false);
        var inner = MixedType<DateOnly>(!outerModern, useCase: true);
        var custom = Json("host-value", "host-key");
        var canonical = Json("2026-01-20", "2026-01-20");
        var outerJson = outerModern ? canonical : custom;
        var innerJson = outerModern ? custom : canonical;
        var entered = 0;
        JsonSerializerOptions? retained = null;
        var options = new JsonSerializerOptions
        {
            Converters =
            {
                new MixedConverter<DateOnly>(nested =>
                {
                    if (entered++ != 0)
                    {
                        entered--;
                        return;
                    }
                    try
                    {
                        retained = nested;
                        var value = JsonSerializer.Deserialize(innerJson, inner, nested);
                        Assert.Equal(innerJson, JsonSerializer.Serialize(value, inner, nested));
                        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
                            outerModern ? canonical : custom, inner, nested));
                    }
                    finally
                    {
                        entered--;
                    }
                }),
                new HostDateConverter(),
            },
        };
        var item = JsonSerializer.Deserialize(outerJson, outer, options);
        Assert.NotNull(item);
        Assert.Equal(outerJson, JsonSerializer.Serialize(item, outer, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(innerJson, outer, options));
        Assert.Equal(Day, JsonSerializer.Deserialize<DateOnly>("\"01/20/2026\"", retained));
        Assert.Equal(item, JsonSerializer.Deserialize(outerJson, outer, options));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void JoinedHostWork_UsesTheOperationRule_UntilItEnds(bool modern)
    {
        var type = MixedType<DateOnly>(modern, useCase: false);
        var json = modern ? Json("2026-01-20", "2026-01-20") : Json("host-value", "host-key");
        var seen = new HashSet<JsonSerializerOptions>(ReferenceEqualityComparer.Instance);
        ExecutionContext? captured = null;
        JsonSerializerOptions? retained = null;
        var options = new JsonSerializerOptions
        {
            Converters =
            {
                new MixedConverter<DateOnly>(nested =>
                {
                    retained = nested;
                    captured = ExecutionContext.Capture();
                    OnJoinedThread(() =>
                    {
                        seen.Add(nested);
                        seen.Add(TrulicJson.ExactOptions(nested));
                        var text = modern ? "\"01/20/2026\"" : "\"host-value\"";
                        Assert.Equal(Day, JsonSerializer.Deserialize<DateOnly>(text, nested));
                        Assert.Equal(modern ? "\"2026-01-20\"" : text, JsonSerializer.Serialize(Day, nested));
                        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTimeOffset>(
                            "\"2026-01-20T08:00:00\"", nested));
                    });
                }),
                new HostDateConverter(),
            },
        };
        var item = JsonSerializer.Deserialize(json, type, options);
        Assert.NotNull(item);
        Assert.Equal(json, JsonSerializer.Serialize(item, type, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(
            modern ? Json("host-value", "host-key") : Json("2026-01-20", "2026-01-20"), type, options));
        Assert.Equal(2, seen.Count);

        Assert.NotNull(captured);
        ExecutionContext.Run(captured, _ =>
            Assert.Equal(Day, JsonSerializer.Deserialize<DateOnly>("\"01/20/2026\"", retained)), state: null);
        Assert.Equal(item, JsonSerializer.Deserialize(json, type, options));
    }

    private static void OnJoinedThread(Action run)
    {
        ExceptionDispatchInfo? failure = null;
        var worker = new Thread(() =>
        {
            try { run(); }
            catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
        });
        worker.Start();
        worker.Join();
        failure?.Throw();
    }

    private static string Json(string value, string key, string instant = Instant) =>
        $$$$"""{"V":{"Civil":"{{{{value}}}}","Entries":{"{{{{key}}}}":"{{{{instant}}}}"}}}""";

    private static Type MixedType<T>(bool modern, bool useCase) where T : struct =>
        (modern ? Modern : Legacy).Value.GetType(useCase ? "Test.Civil.Group`1+Variants+Item" : "Test.Civil.Box`1", throwOnError: true)!
            .MakeGenericType(typeof(TrulicMap<T, DateTimeOffset>));

    private static Assembly Compile(bool modern) => TimeTextJsonBoundaryGridTests.Compile("""
        module Test.Civil

        shape Box<T> {
          V: T
        }

        union Group<T> {
          Item(V: T)
        }
        """, modern ? ["NET6_0_OR_GREATER"] : []);

    private sealed class MixedConverter<T>(Action<JsonSerializerOptions>? reenter = null)
        : JsonConverter<TrulicMap<T, DateTimeOffset>> where T : struct
    {
        public override TrulicMap<T, DateTimeOffset> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            reenter?.Invoke(options);
            using var document = JsonDocument.ParseValue(ref reader);
            var civil = document.RootElement.GetProperty("Civil").Deserialize<T>(options);
            var pair = document.RootElement.GetProperty("Entries").Deserialize<Dictionary<T, DateTimeOffset>>(options)!.Single();
            Assert.Equal(civil, pair.Key);
            return TrulicMap.Of((pair.Key, pair.Value));
        }

        public override void Write(Utf8JsonWriter writer, TrulicMap<T, DateTimeOffset> value, JsonSerializerOptions options)
        {
            reenter?.Invoke(options);
            var pair = value.Single();
            writer.WriteStartObject();
            writer.WritePropertyName("Civil");
            JsonSerializer.Serialize(writer, pair.Key, options);
            writer.WritePropertyName("Entries");
            JsonSerializer.Serialize(writer, new Dictionary<T, DateTimeOffset> { [pair.Key] = pair.Value }, options);
            writer.WriteEndObject();
        }
    }

    private sealed class HostDateConverter : JsonConverter<DateOnly>
    {
        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ReadDate(ref reader, "host-value", options);

        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
            WriteDate(writer, "host-value", options, propertyName: false);

        public override DateOnly ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ReadDate(ref reader, "host-key", options);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options) =>
            WriteDate(writer, "host-key", options, propertyName: true);

        private static DateOnly ReadDate(ref Utf8JsonReader reader, string expected, JsonSerializerOptions options)
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DateTimeOffset>("\"2026-01-20T08:00:00\"", options));
            return reader.GetString() == expected ? Day : throw new JsonException();
        }

        private static void WriteDate(Utf8JsonWriter writer, string text, JsonSerializerOptions options, bool propertyName)
        {
            var instant = new DateTimeOffset(2026, 1, 20, 10, 0, 0, TimeSpan.FromHours(2));
            Assert.Equal($"\"{Instant}\"", JsonSerializer.Serialize(instant, options));
            if (propertyName)
                writer.WritePropertyName(text);
            else
                writer.WriteStringValue(text);
        }
    }
}
