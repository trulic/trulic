using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// End-to-end coverage for <c>Input&lt;T&gt;</c> (#1761), <c>boundary.casing</c> (#1669),
/// and <see cref="JsonSerializer"/> alignment with boundary creation parsing (#1645).
/// </summary>
public sealed class BoundaryInputCasingJsonTests
{
    private const string FormModule = """
        module Probe.Forms

        tag Secret propagates redacts

        type Email: String
          check value.contains("@") rejects InvalidEmail("must contain @")

        type SecretCode: String
          check value.Length >= 4 rejects InvalidLength("at least 4 chars")

        shape Customer {
          Email: Email
          @Secret
          Pin: SecretCode
        }

        shape OrderForm {
          Customer: Customer
          Subtotal: Decimal
            check Subtotal >= 0 rejects OutOfRange("subtotal must be non-negative")
          Total: Decimal
            check Total >= 0 rejects OutOfRange("total must be non-negative")
          Note: Option<String>
          check Total >= Subtotal rejects TotalsMismatch("total must cover subtotal")
        }
        """;

    private const string ResidualsModule = """
        module Probe.Residuals

        shape Line { Qty: Integer }
        shape Holder { L: Line }
        shape Box<T> {
          V: T
          Count: Integer
        }

        union Dir { North }
        union Loaded<T>(List<T>, Line)
        union NonGen { Item(Count: Option<Integer>) }
        union CaseHolder { WrapDir(H: Dir) }
        union RecordArgumentCase { Wrap(L: Loaded<Line>) }
        error Fault { Bad(Count: Option<Integer>) }
        """;

    [Fact]
    public void HostAdapter_SeparatesAliasRejectionFromRuleRejection()
    {
        var assembly = Compile("""
            module Shop.Shipping

            type Quantity: Integer
              check value > 0 rejects InvalidQuantity

            error OrderError { LimitExceeded }

            shape Receipt { Units: Integer }

            pure Ship(qty: Quantity): Receipt rejects OrderError
              check qty <= 10 rejects OrderError.LimitExceeded
            {
              return Receipt { Units: qty }

              verify "per order limit" {
                (11) rejects OrderError.LimitExceeded
                (3) is { Units: 3 }
              }
            }
            """, config: null, extraHostSources: """
            using Trulic.Runtime;

            namespace Shop.Shipping;

            // A host adapter can take the name the compiler used to reserve.
            public static class ShippingFunctionsFacade
            {
                public static string Submit(long raw)
                {
                    Result<Quantity, Quantity.Rejection> qty = Quantity.Create(raw);
                    if (qty.IsError && qty.Error == Quantity.InvalidQuantity) return "invalid";

                    Result<Receipt, OrderError> order = ShippingFunctions.Ship(qty.Value);
                    if (order.IsError && order.Error == OrderError.LimitExceeded) return "refused";
                    return $"sent {order.Value.Units}";
                }
            }
            """);

        var submit = assembly.GetType("Shop.Shipping.ShippingFunctionsFacade")!.GetMethod("Submit")!;
        Assert.Equal(["invalid", "refused", "sent 3"],
            new long[] { 0, 11, 3 }.Select(raw => (string)submit.Invoke(null, [raw])!));
    }

    [Fact]
    public void MapEntry_DraftChecksUseTheSuppliedPair()
    {
        var assembly = Compile("""
            module Shop.Invoices
            error E { BadKey }
            shape Quote {
                Line: MapEntry<String, Option<Integer>>
                  check Line.Key != "coffee" rejects E.BadKey
            }
            """, config: null, extraHostSources: """
            using System.Collections.Generic;
            using Trulic.Runtime;
            using Shop.Invoices;

            public static class QuoteForm
            {
                public static IReadOnlyList<ParseError> Check(string key, bool draft)
                {
                    var fields = new Dictionary<string, object?> { ["Key"] = key, ["Value"] = null };
                    var raw = new Dictionary<string, object?> { ["Line"] = fields };
                    return draft ? Quote.ParseInput(raw).Errors : Quote.Parse(raw).Errors;
                }
            }
            """);
        var method = assembly.GetType("QuoteForm")!.GetMethod("Check")!;
        foreach (var draft in new[] { false, true })
        {
            Assert.Empty((IReadOnlyList<ParseError>)method.Invoke(null, ["tea", draft])!);
            Assert.Equal([new ParseError("Line", "Custom:BadKey")],
                (IReadOnlyList<ParseError>)method.Invoke(null, ["coffee", draft])!);
        }
    }

    [Fact]
    public void InputT_IncompleteForm_TwoErrors_NestedSecret_CrossField_AndCorrection()
    {
        var assembly = Compile(FormModule, config: null, extraHostSources:
            """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Json;
            using Trulic.Runtime;
            using Probe.Forms;

            namespace HostHarness;

            public static class FormRunner
            {
                public static string Run()
                {
                    // 1. Incomplete form with two independent supplied errors and a nested @Secret failure.
                    var incomplete = new Dictionary<string, object?>
                    {
                        ["Customer"] = new Dictionary<string, object?>
                        {
                            ["Email"] = "not-an-email",
                            ["Pin"] = "99",
                        },
                        ["Subtotal"] = -5m,
                        // Total omitted (must NOT report MissingRequired in Input<T>.Errors)
                        // Note omitted (Option<String> -> None)
                    };
                    Input<OrderForm> formInput = OrderForm.ParseInput(incomplete);
                    if (formInput.IsValid) throw new Exception("Expected incomplete form input to have errors");
                    if (!ReferenceEquals(formInput.Raw, incomplete)) throw new Exception("Expected Raw to retain original input");
                    var paths = formInput.Errors.Select(e => $"{e.Path}:{e.Code}").ToArray();
                    if (string.Join(",", paths) != "Customer.Email:InvalidEmail,Customer.Pin:InvalidLength,Subtotal:OutOfRange")
                        throw new Exception("Unexpected partial errors: " + string.Join(",", paths));
                    // Verify nested @Secret value is redacted from Message and Meta.
                    var pinErr = formInput.Errors.Single(e => e.Path == "Customer.Pin");
                    if ((pinErr.Message?.Contains("99") ?? false) || (pinErr.Meta?.Values.Any(v => v.Contains("99")) ?? false))
                        throw new Exception("Secret Pin leaked into ParseError");
                    // Verify deterministic ToErrorMap.
                    var map = formInput.ToErrorMap();
                    if (map.Count != 3 || map["Subtotal"][0] != "subtotal must be non-negative")
                        throw new Exception("Unexpected error map");

                    // 2. Explicit null on required field IS reported in Input<T>, while explicit null on Option<String> is valid.
                    var nullRequired = new Dictionary<string, object?>
                    {
                        ["Customer"] = new Dictionary<string, object?> { ["Email"] = "a@b.com", ["Pin"] = "1234" },
                        ["Subtotal"] = 10m,
                        ["Total"] = null,
                        ["Note"] = null,
                    };
                    var nullInput = OrderForm.ParseInput(nullRequired);
                    if (nullInput.IsValid || nullInput.Errors.Count != 1 || nullInput.Errors[0].Path != "Total" || nullInput.Errors[0].Code != "MissingRequired")
                        throw new Exception("Explicit null on required field must report MissingRequired: " + string.Join(",", nullInput.Errors));

                    // 3. Cross-field failure is silent in Input<T>, reported by both input.Parse() and OrderForm.Parse(input).
                    var badCross = new Dictionary<string, object?>
                    {
                        ["Customer"] = new Dictionary<string, object?> { ["Email"] = "a@b.com", ["Pin"] = "1234" },
                        ["Subtotal"] = 20m,
                        ["Total"] = 10m,
                    };
                    var crossInput = OrderForm.ParseInput(badCross);
                    if (!crossInput.IsValid) throw new Exception("Cross-field check must stay deferred in Input<T>");
                    var r1 = crossInput.Parse();
                    var r2 = OrderForm.Parse(crossInput);
                    var r3 = OrderForm.Parse(badCross);
                    if (r1.IsSuccess || r2.IsSuccess || r3.IsSuccess) throw new Exception("Expected cross-field check to fail full Parse");
                    if (!r1.Errors.SequenceEqual(r2.Errors) || !r1.Errors.SequenceEqual(r3.Errors))
                        throw new Exception("Full parse results differed across entry points");
                    if (r1.Errors.Count != 1 || r1.Errors[0].Code != "Custom:TotalsMismatch")
                        throw new Exception("Unexpected cross-field error: " + string.Join(",", r1.Errors));

                    // 4. Successful correction + JSON deserialization into Input<OrderForm> + Input.From<OrderForm>.
                    const string validJson = "{\"Customer\":{\"Email\":\"ok@example.com\",\"Pin\":\"1234\"},\"Subtotal\":10,\"Total\":15,\"Note\":null}";
                    var jsonInput = JsonSerializer.Deserialize<Input<OrderForm>>(validJson)!;
                    if (!jsonInput.IsValid) throw new Exception("Valid JSON Input<T> had errors");
                    var fromJson1 = jsonInput.Parse();
                    var fromJson2 = OrderForm.Parse(jsonInput);
                    var fromStatic = Input.From<OrderForm>(new Dictionary<string, object?>
                    {
                        ["Customer"] = new Dictionary<string, object?> { ["Email"] = "ok@example.com", ["Pin"] = "1234" },
                        ["Subtotal"] = 10m,
                        ["Total"] = 15m,
                    }).Parse();
                    if (!fromJson1.IsSuccess || !fromJson2.IsSuccess || !fromStatic.IsSuccess)
                        throw new Exception("Valid form failed to parse");
                    if (!fromJson1.Value.Equals(fromJson2.Value) || !fromJson1.Value.Equals(fromStatic.Value))
                        throw new Exception("Parsed domain values differed across entry points");
                    if (!fromJson1.Value.Note.IsNone)
                        throw new Exception("Expected Note to be None");
                    return "ok";
                }
            }
            """);

        var runner = assembly.GetType("HostHarness.FormRunner")!;
        Assert.Equal("ok", runner.GetMethod("Run")!.Invoke(null, null));
    }

    /// <summary>A parse error leaves the value of a tagged field out. A tag on the shape protects each field, so it
    /// gives the same errors as the tag on the fields; without a tag the errors name the value.</summary>
    [Theory]
    [InlineData("", "", """Pins["key-9150"] InvalidFormat 9151x""")]
    [InlineData("", "@Vault", "Pins InvalidFormat ")]
    [InlineData("@Vault", "", "Pins InvalidFormat ")]
    public void ATagOnAShape_KeepsItsValuesOutOfParseErrors(string onShape, string onField, string error)
    {
        var assembly = Compile($$"""
            module Probe.Whole
            tag Vault redacts
            {{onShape}}
            shape Card {
              {{onField}} Pins: Map<String, Integer>
            }
            """, config: null, extraHostSources: """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Json;
            using Probe.Whole;

            public static class Runner
            {
                private static string Json()
                {
                    try
                    {
                        JsonSerializer.Deserialize<Card>("{\"Pins\":{\"key-9150\":\"9151x\"}}");
                        return "parsed";
                    }
                    catch (JsonException ex)
                    {
                        return ex.Path + " " + ex.Message;
                    }
                }

                public static string[] Run()
                {
                    var parsed = Card.Parse(new Dictionary<string, object?>
                    {
                        ["Pins"] = new Dictionary<string, object?> { ["key-9150"] = "9151x" },
                    });
                    return [
                        string.Join(" | ", parsed.Errors.Select(e => $"{e.Path} {e.Code} {string.Join(",", e.Meta?.Values ?? [])}")),
                        Json(),
                    ];
                }
            }
            """);
        var errors = (string[])assembly.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;
        var path = error[..error.IndexOf(' ', StringComparison.Ordinal)];
        Assert.Equal([error, $"$.{path} not a Card at '{path}': InvalidFormat"], errors);
    }

    [Fact]
    public void BoundaryCasingConfig_ParsesValidatesAndInherits()
    {
        var (camel, camelDiags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "camel" } }""", "trulic.json");
        Assert.Empty(camelDiags);
        Assert.Equal(BoundaryCasing.Camel, camel.Boundary.Casing);

        var (pascal, pascalDiags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "pascal" } }""", "trulic.json");
        Assert.Empty(pascalDiags);
        Assert.Equal(BoundaryCasing.Pascal, pascal.Boundary.Casing);

        var (badValue, badDiags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "snake" } }""", "trulic.json");
        Assert.Equal(BoundaryCasing.Pascal, badValue.Boundary.Casing);
        Assert.Contains(badDiags, d => d.Code == DiagnosticCodes.ConfigInvalidBoundary);

        var (badKey, badKeyDiags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "other": true } }""", "trulic.json");
        Assert.Contains(badKeyDiags, d => d.Code == DiagnosticCodes.ConfigUnknownField);

        var inherited = TrulicProjectConfigLoader.Inherit(camel, TrulicProjectConfig.Empty);
        Assert.Equal(BoundaryCasing.Camel, inherited.Boundary.Casing);
        var overridden = TrulicProjectConfigLoader.Inherit(camel, pascal);
        Assert.Equal(BoundaryCasing.Pascal, overridden.Boundary.Casing);
    }

    [Fact]
    public void BoundaryCasingCamel_CollisionReportsBothFieldsAtSource()
    {
        var module = TrulicParser.Parse("""
            module Probe.Collision

            shape Bad {
              ID: String
              Id: String
            }
            """);
        var (config, configDiags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "camel" } }""", "trulic.json");
        Assert.Empty(configDiags);

        var analysis = SemanticAnalyzer.Analyze([module], config);
        var collisions = analysis.Diagnostics.Where(d => d.Code == DiagnosticCodes.BoundaryWireNameCollision).ToList();
        Assert.Equal(2, collisions.Count);
        Assert.Equal(new[] { 4, 5 }, collisions.Select(d => d.Location.Line).Order().ToArray());
        Assert.All(collisions, d => Assert.Contains("id", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void BoundaryCasingCamel_UsesCamelJsonKeysAndParseErrorPaths()
    {
        var (config, configDiags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "camel" } }""", "trulic.json");
        Assert.Empty(configDiags);

        var assembly = Compile(FormModule, config, extraHostSources:
            """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Text.Json;
            using Trulic.Runtime;
            using Probe.Forms;

            namespace HostHarness;

            public static class CamelRunner
            {
                public static string Run()
                {
                    const string validJson = "{\"customer\":{\"email\":\"ok@example.com\",\"pin\":\"1234\"},\"subtotal\":10,\"total\":15,\"note\":\"hi\"}";
                    var deserialized = JsonSerializer.Deserialize<OrderForm>(validJson)!;
                    var serialized = JsonSerializer.Serialize(deserialized);
                    if (serialized != validJson)
                        throw new Exception("Unexpected camelCase JSON: " + serialized);

                    var parsed = OrderForm.Parse(JsonSerializer.Deserialize<JsonElement>(validJson));
                    if (!parsed.IsSuccess || !parsed.Value.Equals(deserialized))
                        throw new Exception("CamelCase Parse did not match JsonSerializer");

                    // PascalCase keys must NOT match under camel casing.
                    var pascalParsed = OrderForm.Parse(new Dictionary<string, object?>
                    {
                        ["Customer"] = new Dictionary<string, object?> { ["Email"] = "ok@example.com", ["Pin"] = "1234" },
                        ["Subtotal"] = 10m,
                        ["Total"] = 15m,
                    });
                    if (pascalParsed.IsSuccess)
                        throw new Exception("PascalCase keys should fail under camel casing");
                    var paths = pascalParsed.Errors.Select(e => e.Path).ToArray();
                    if (string.Join(",", paths) != "customer,subtotal,total")
                        throw new Exception("Expected camelCase ParseError.Path values, got: " + string.Join(",", paths));

                    // Nested error path uses camelCase segments.
                    var nestedInput = OrderForm.ParseInput(new Dictionary<string, object?>
                    {
                        ["customer"] = new Dictionary<string, object?> { ["email"] = "bad", ["pin"] = "1234" },
                    });
                    if (nestedInput.IsValid || nestedInput.Errors[0].Path != "customer.email")
                        throw new Exception("Expected customer.email path, got: " + string.Join(",", nestedInput.Errors));

                    return "ok";
                }
            }
            """);

        var runner = assembly.GetType("HostHarness.CamelRunner")!;
        Assert.Equal("ok", runner.GetMethod("Run")!.Invoke(null, null));
    }

    [Fact]
    public void Residuals_JsonSerializerRefusesEveryInvalidPayloadWithExactFieldPath()
    {
        var assembly = Compile(ResidualsModule, config: null, extraHostSources:
            """
            using System;
            using System.Collections.Generic;
            using System.Text.Json;
            using Trulic.Runtime;
            using Probe.Residuals;

            namespace HostHarness;

            public sealed record HostDto(string? Name);

            public static class ResidualsRunner
            {
                private static void AssertRefused<T>(string json, string expectedPath)
                {
                    try
                    {
                        JsonSerializer.Deserialize<T>(json);
                    }
                    catch (JsonException ex)
                    {
                        if (ex.GetType() != typeof(JsonException))
                            throw new Exception($"Expected exact JsonException, got {ex.GetType().FullName}");
                        if (ex.Path != expectedPath)
                            throw new Exception($"Expected JsonException.Path '{expectedPath}' for {typeof(T).Name} on {json}, got '{ex.Path}' ({ex.Message})");
                        return;
                    }
                    throw new Exception($"Expected JsonException for {typeof(T).Name} on {json}");
                }

                public static string Run()
                {
                    // 1. Plain records and host-closed generic record over Trulic record.
                    AssertRefused<Holder>("{\"L\":null}", "$.L");
                    AssertRefused<Line>("{}", "$.Qty");
                    AssertRefused<Box<Line>>("{\"V\":{},\"Count\":1}", "$.V.Qty");

                    // Host DTO argument keeps host rules (missing/null HostDto property succeeds).
                    var hostBox1 = JsonSerializer.Deserialize<Box<HostDto>>("{\"V\":{},\"Count\":1}")!;
                    if (hostBox1.V.Name is not null || hostBox1.Count != 1)
                        throw new Exception("Box<HostDto> did not preserve host DTO defaults");
                    var hostBox2 = JsonSerializer.Deserialize<Box<HostDto>>("{\"V\":{\"Name\":\"ok\"},\"Count\":2}")!;
                    if (hostBox2.V.Name != "ok" || hostBox2.Count != 2)
                        throw new Exception("Box<HostDto> failed on valid host DTO");

                    // Valid controls compared with Parse.
                    var validLine = JsonSerializer.Deserialize<Line>("{\"Qty\":7}")!;
                    var parsedLine = Line.Parse(new Dictionary<string, object?> { ["Qty"] = 7L }).Value;
                    if (!validLine.Equals(parsedLine)) throw new Exception("Line mismatch");

                    var validHolder = JsonSerializer.Deserialize<Holder>("{\"L\":{\"Qty\":7}}")!;
                    var parsedHolder = Holder.Parse(new Dictionary<string, object?> { ["L"] = new Dictionary<string, object?> { ["Qty"] = 7L } }).Value;
                    if (!validHolder.Equals(parsedHolder)) throw new Exception("Holder mismatch");

                    var validBoxLine = JsonSerializer.Deserialize<Box<Line>>("{\"V\":{\"Qty\":7},\"Count\":1}")!;
                    if (validBoxLine.V.Qty != 7 || validBoxLine.Count != 1) throw new Exception("Box<Line> mismatch");

                    // 2. Standalone union and error case records.
                    AssertRefused<NonGen.Variants.Item>("{\"Count\":\"bad\"}", "$.Count");
                    AssertRefused<Fault.Variants.Bad>("{\"Count\":\"bad\"}", "$.Count");
                    AssertRefused<CaseHolder.Variants.WrapDir>("{\"H\":null}", "$.H");
                    AssertRefused<RecordArgumentCase.Variants.Wrap>("{\"L\":{\"case\":\"List<T>\",\"value\":[{}]}}", "$.L.value[0].Qty");

                    // Valid controls for standalone case records.
                    var itemSome = JsonSerializer.Deserialize<NonGen.Variants.Item>("{\"Count\":3}")!;
                    var itemNone = JsonSerializer.Deserialize<NonGen.Variants.Item>("{}")!;
                    var itemNull = JsonSerializer.Deserialize<NonGen.Variants.Item>("{\"Count\":null}")!;
                    if (!itemSome.Count.IsSome || itemSome.Count.Value != 3 || !itemNone.Count.IsNone || !itemNull.Count.IsNone)
                        throw new Exception("NonGen.Variants.Item did not use Option boundary form");

                    var faultSome = JsonSerializer.Deserialize<Fault.Variants.Bad>("{\"Count\":9}")!;
                    var faultNone = JsonSerializer.Deserialize<Fault.Variants.Bad>("{}")!;
                    if (!faultSome.Count.IsSome || faultSome.Count.Value != 9 || !faultNone.Count.IsNone)
                        throw new Exception("Fault.Variants.Bad did not use Option boundary form");

                    var wrapDir = JsonSerializer.Deserialize<CaseHolder.Variants.WrapDir>("{\"H\":{\"$type\":\"North\"}}")!;
                    if (!wrapDir.H.Equals(Dir.North)) throw new Exception("CaseHolder.Variants.WrapDir mismatch");

                    var wrapList = JsonSerializer.Deserialize<RecordArgumentCase.Variants.Wrap>("{\"L\":{\"case\":\"List<T>\",\"value\":[{\"Qty\":5}]}}")!;
                    var parsedWrap = RecordArgumentCase.Parse(new Dictionary<string, object?>
                    {
                        ["$type"] = "Wrap",
                        ["L"] = new Dictionary<string, object?>
                        {
                            ["case"] = "List<T>",
                            ["value"] = new object?[] { new Dictionary<string, object?> { ["Qty"] = 5L } },
                        },
                    });
                    if (!parsedWrap.IsSuccess || !wrapList.Equals(parsedWrap.Value))
                        throw new Exception("RecordArgumentCase.Variants.Wrap did not match Parse");

                    return "ok";
                }
            }
            """);

        var runner = assembly.GetType("HostHarness.ResidualsRunner")!;
        Assert.Equal("ok", runner.GetMethod("Run")!.Invoke(null, null));
    }

    [Fact]
    public void ReviewRegressions_SecretMapKeys_CaseNaming_InputSoundness_GenericInput_OptionAlias_AndPaths()
    {
        const string module = """
            module Probe.ReviewBoundary

            tag Secret propagates redacts

            shape CheckedLine {
              Qty: Integer
                check Qty > 0 rejects NonPositive("must be positive")
            }

            shape GenericBox<T> {
              V: T
              Count: Integer
            }

            shape QuadBox<A, B, C, D> {
              First: A
              Second: B
              Third: C
              Fourth: D
            }

            shape Wide14<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14> {
              A1: T1
              A2: T2
              A3: T3
              A4: T4
              A5: T5
              A6: T6
              A7: T7
              A8: T8
              A9: T9
              A10: T10
              A11: T11
              A12: T12
              A13: T13
              A14: T14
            }

            shape TokenBag {
              Entries: Map<String, Integer>
            }

            shape SecretMapHolder {
              @Secret
              Tokens: Map<String, Integer>
            }

            shape NestedSecretHolder {
              @Secret
              Bag: TokenBag
            }

            union Named {
              Item(DisplayName: String)
            }

            error NamedFault {
              Bad(DisplayName: String)
            }

            type MaybeCount: Option<Integer>
              check true rejects Impossible

            type ChainedMaybeCount: MaybeCount
              check true rejects Impossible

            shape MaybeHolder {
              Direct: MaybeCount
              Chained: ChainedMaybeCount
              Items: List<MaybeCount>
            }

            union MaybeUnion {
              Wrapped(Val: MaybeCount)
            }

            shape OuterLineHolder {
              Inner: CheckedLine
            }

            shape CheckedListLine {
              Items: List<Integer>
              check Items.Length > 0 rejects EmptyItems("items required")
            }

            @Secret
            shape WholeSecretDirHolder {
              Guard: Dir
            }

            shape SecretDirHolder {
              @Secret
              Guard: Dir
            }

            shape Pair {
              A: Integer
              B: Integer
            }

            type PositivePair: Pair
              check value.A > 0 rejects BadA("A must be positive")

            union Dir {
              North
            }

            shape Duo {
              First: Dir
              Second: Dir
            }
            """;

        var assembly = Compile(module, config: null, extraHostSources:
            """
            using System;
            using System.Collections.Generic;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Trulic.Runtime;
            using Probe.ReviewBoundary;

            namespace HostHarness;

            public sealed record HostEnvelope(CheckedLine Payload);
            public sealed record OuterHostEnvelope(OuterLineHolder Payload);

            public sealed class SingleUseList(params object?[] items) : System.Collections.Generic.IEnumerable<object?>
            {
                public int Enumerations { get; private set; }
                public System.Collections.Generic.IEnumerator<object?> GetEnumerator()
                {
                    if (++Enumerations > 1)
                        throw new InvalidOperationException("Single-use sequence enumerated twice.");
                    foreach (var item in items) yield return item;
                }
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public sealed class EmptyEnumerableOnly : System.Collections.IEnumerable
            {
                public System.Collections.IEnumerator GetEnumerator() { yield break; }
            }

            public sealed class DottedPathThrowingDirConverter : JsonConverter<Dir>
            {
                public override Dir Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                    throw new JsonException("bad entry", "$.opaque-dotted-key.leaf", null, null);
                public override void Write(Utf8JsonWriter writer, Dir value, JsonSerializerOptions options) =>
                    writer.WriteStringValue("N");
            }

            public sealed class CountingDirFactory : JsonConverterFactory
            {
                public int CreateCount { get; private set; }
                public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(Dir);
                public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
                {
                    CreateCount++;
                    return new DirTokenConverter();
                }

                private sealed class DirTokenConverter : JsonConverter<Dir>
                {
                    public override Dir Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
                        reader.GetString() == "N" ? Dir.North : throw new JsonException("bad dir");
                    public override void Write(Utf8JsonWriter writer, Dir value, JsonSerializerOptions options) =>
                        writer.WriteStringValue("N");
                }
            }

            public static class ReviewRunner
            {
                public static string Run()
                {
                    // P1-4: secret map keys never leak in ParseError or JsonException
                    var parsedMap = SecretMapHolder.Parse(new Dictionary<string, object?>
                    {
                        ["Tokens"] = new Dictionary<string, object?> { ["secret-123"] = "bad" },
                    });
                    if (parsedMap.IsSuccess || parsedMap.Errors[0].Path.Contains("secret-123", StringComparison.Ordinal))
                        throw new Exception("Secret map key leaked into ParseError: " + string.Join(",", parsedMap.Errors));
                    try
                    {
                        JsonSerializer.Deserialize<SecretMapHolder>("{\"Tokens\":{\"secret-123\":\"bad\"}}");
                        throw new Exception("Expected JsonException for bad secret map value");
                    }
                    catch (JsonException ex)
                    {
                        if ((ex.Path?.Contains("secret-123", StringComparison.Ordinal) ?? false)
                            || ex.Message.Contains("secret-123", StringComparison.Ordinal))
                            throw new Exception($"Secret map key leaked into JsonException: path={ex.Path} msg={ex.Message}");
                    }

                    // P1-6: standalone union/error case records honor host PropertyNamingPolicy
                    var camel = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
                    var item = JsonSerializer.Deserialize<Named.Variants.Item>("{\"displayName\":\"hello\"}", camel)!;
                    if (item.DisplayName != "hello" || JsonSerializer.Serialize(item, camel) != "{\"displayName\":\"hello\"}")
                        throw new Exception("Named.Variants.Item failed camel naming policy");
                    var fault = JsonSerializer.Deserialize<NamedFault.Variants.Bad>("{\"displayName\":\"oops\"}", camel)!;
                    if (fault.DisplayName != "oops" || JsonSerializer.Serialize(fault, camel) != "{\"displayName\":\"oops\"}")
                        throw new Exception("NamedFault.Variants.Bad failed camel naming policy");

                    // P1-7: forged Input.Create delegate cannot bypass T.Parse(input)
                    var forged = Input.Create<CheckedLine>(null, static (_, _, _) => ParseResult.Success(CheckedLine.Create(1).Value));
                    if (CheckedLine.Parse(forged).IsSuccess)
                        throw new Exception("CheckedLine.Parse(forged) must not accept forged delegate");
                    if (CheckedLine.Parse((object)forged).IsSuccess)
                        throw new Exception("CheckedLine.Parse((object)forged) must not accept forged delegate");

                    // P1-8: Input<T> factories work for host-closed generics (JSON + Input.From + partial + full)
                    var genPartial = JsonSerializer.Deserialize<Input<GenericBox<CheckedLine>>>("{\"V\":{}}")!;
                    if (!genPartial.IsValid)
                        throw new Exception("Partial GenericBox<CheckedLine> with omitted fields should be valid: " + string.Join(",", genPartial.Errors));
                    if (genPartial.Parse().IsSuccess)
                        throw new Exception("Incomplete GenericBox<CheckedLine> must fail full Parse");
                    var genFull = JsonSerializer.Deserialize<Input<GenericBox<CheckedLine>>>("{\"V\":{\"Qty\":4},\"Count\":2}")!;
                    var genRes = genFull.Parse();
                    var genRes2 = GenericBox<CheckedLine>.Parse(genFull);
                    if (!genRes.IsSuccess || !genRes2.IsSuccess || !genRes.Value.Equals(genRes2.Value) || genRes.Value.V.Qty != 4)
                        throw new Exception("Closed generic Input<T> full Parse failed");
                    var genFrom = Input.From<GenericBox<CheckedLine>>(new Dictionary<string, object?>
                    {
                        ["V"] = new Dictionary<string, object?> { ["Qty"] = 7L },
                        ["Count"] = 1L,
                    }).Parse();
                    if (!genFrom.IsSuccess || genFrom.Value.V.Qty != 7)
                        throw new Exception("Input.From<GenericBox<CheckedLine>> failed");

                    // P2-9: host PropertyNamingPolicy path, Box<List<Line>> indexed path, host DTO envelope path
                    try
                    {
                        JsonSerializer.Deserialize<CheckedLine>("{\"qty\":\"bad\"}", camel);
                        throw new Exception("Expected JsonException for camel qty");
                    }
                    catch (JsonException ex)
                    {
                        if (ex.Path != "$.qty")
                            throw new Exception($"Expected $.qty, got {ex.Path}");
                    }
                    try
                    {
                        JsonSerializer.Deserialize<GenericBox<List<CheckedLine>>>("{\"V\":[{}],\"Count\":1}");
                        throw new Exception("Expected JsonException for GenericBox<List<CheckedLine>>");
                    }
                    catch (JsonException ex)
                    {
                        if (ex.Path != "$.V[0].Qty")
                            throw new Exception($"Expected $.V[0].Qty, got {ex.Path}");
                    }
                    try
                    {
                        JsonSerializer.Deserialize<HostEnvelope>("{\"Payload\":{}}");
                        throw new Exception("Expected JsonException for HostEnvelope");
                    }
                    catch (JsonException ex)
                    {
                        if (ex.Path != "$.Payload" || !ex.Message.Contains("Qty", StringComparison.Ordinal))
                            throw new Exception($"Expected $.Payload with Qty detail, got path={ex.Path} msg={ex.Message}");
                    }

                    // P2-10: constrained Option alias round-trips Some and None standalone, chained, in records, and in lists
                    var someMaybe = JsonSerializer.Deserialize<MaybeCount>("1");
                    if (!someMaybe.Value.IsSome || someMaybe.Value.Value != 1 || JsonSerializer.Serialize(someMaybe) != "1")
                        throw new Exception("MaybeCount Some(1) round-trip failed");
                    var noneMaybe = JsonSerializer.Deserialize<MaybeCount>("null");
                    if (!noneMaybe.Value.IsNone || JsonSerializer.Serialize(noneMaybe) != "null")
                        throw new Exception("MaybeCount None round-trip failed");
                    var maybeHolderJson = "{\"Direct\":null,\"Chained\":null,\"Items\":[1,null]}";
                    var maybeHolder = JsonSerializer.Deserialize<MaybeHolder>(maybeHolderJson)!;
                    if (!maybeHolder.Direct.Value.IsNone || !maybeHolder.Chained.Value.Value.IsNone || maybeHolder.Items.Length != 2 || !maybeHolder.Items[0].Value.IsSome || !maybeHolder.Items[1].Value.IsNone)
                        throw new Exception("MaybeHolder null/None parse failed");
                    if (JsonSerializer.Serialize(maybeHolder) != maybeHolderJson)
                        throw new Exception("MaybeHolder round-trip mismatch: " + JsonSerializer.Serialize(maybeHolder));

                    // Nested @Secret record containing untagged map strips map keys on both Parse and JsonException
                    using (var nestedDoc = JsonDocument.Parse("{\"Bag\":{\"Entries\":{\"nested-key-999\":\"bad\"}}}"))
                    {
                        var nestedParse = NestedSecretHolder.Parse(nestedDoc.RootElement);
                        if (nestedParse.IsSuccess)
                            throw new Exception("Expected NestedSecretHolder parse failure");
                        foreach (var err in nestedParse.Errors)
                            if (err.Path.Contains("nested-key-999", StringComparison.Ordinal))
                                throw new Exception($"Nested map key leaked in ParseError: {err.Path}");
                    }
                    try
                    {
                        JsonSerializer.Deserialize<NestedSecretHolder>("{\"Bag\":{\"Entries\":{\"nested-key-999\":\"bad\"}}}");
                        throw new Exception("Expected JsonException for NestedSecretHolder");
                    }
                    catch (JsonException ex)
                    {
                        if ((ex.Path ?? "").Contains("nested-key-999", StringComparison.Ordinal) || ex.Message.Contains("nested-key-999", StringComparison.Ordinal))
                            throw new Exception($"Nested map key leaked in JsonException: path={ex.Path} msg={ex.Message}");
                    }
                    try
                    {
                        JsonSerializer.Deserialize<NestedSecretHolder>("{\"bag\":{\"entries\":{\"camel-key-777\":\"bad\"}}}", new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                        throw new Exception("Expected JsonException for NestedSecretHolder under CamelCase");
                    }
                    catch (JsonException ex)
                    {
                        if ((ex.Path ?? "").Contains("camel-key-777", StringComparison.Ordinal) || ex.Message.Contains("camel-key-777", StringComparison.Ordinal))
                            throw new Exception($"Nested map key leaked under CamelCase: path={ex.Path} msg={ex.Message}");
                    }

                    // Option alias inside generic container (GenericBox<MaybeCount>), reflection list/map parsers, and union case fields
                    var boxNone = JsonSerializer.Deserialize<GenericBox<MaybeCount>>("{\"V\":null,\"Count\":1}")!;
                    if (!boxNone.V.Value.IsNone || boxNone.Count != 1 || JsonSerializer.Serialize(boxNone) != "{\"V\":null,\"Count\":1}")
                        throw new Exception("GenericBox<MaybeCount> None round-trip failed");
                    var boxSome = JsonSerializer.Deserialize<GenericBox<MaybeCount>>("{\"V\":7,\"Count\":2}")!;
                    if (!boxSome.V.Value.IsSome || boxSome.V.Value.Value != 7 || JsonSerializer.Serialize(boxSome) != "{\"V\":7,\"Count\":2}")
                        throw new Exception("GenericBox<MaybeCount> Some round-trip failed");
                    var boxNoneInput = JsonSerializer.Deserialize<Input<GenericBox<MaybeCount>>>("{\"V\":null,\"Count\":1}")!;
                    if (!boxNoneInput.IsValid || !boxNoneInput.Parse().IsSuccess || !boxNoneInput.Parse().Value.V.Value.IsNone)
                        throw new Exception("Input<GenericBox<MaybeCount>> null failed");
                    var listOptInput = JsonSerializer.Deserialize<Input<GenericBox<TrulicList<MaybeCount>>>>("{\"V\":[1,null],\"Count\":2}")!;
                    if (!listOptInput.IsValid || !listOptInput.Parse().IsSuccess || listOptInput.Parse().Value.V.Length != 2 || !listOptInput.Parse().Value.V[1].Value.IsNone)
                        throw new Exception("Input<GenericBox<TrulicList<MaybeCount>>> null element failed");
                    var mapOptInput = JsonSerializer.Deserialize<Input<GenericBox<TrulicMap<string, MaybeCount>>>>("{\"V\":{\"a\":null,\"b\":3},\"Count\":2}")!;
                    if (!mapOptInput.IsValid || !mapOptInput.Parse().IsSuccess || !mapOptInput.Parse().Value.V.Get("a").Value.Value.IsNone)
                        throw new Exception("Input<GenericBox<TrulicMap<string, MaybeCount>>> null value failed");
                    var unionCaseNull = JsonSerializer.Deserialize<MaybeUnion.Variants.Wrapped>("{\"Val\":null}")!;
                    if (!unionCaseNull.Val.Value.IsNone)
                        throw new Exception("Standalone union case with MaybeCount null failed");
                    var unionJson = JsonSerializer.Serialize<MaybeUnion>(MaybeUnion.Wrapped(noneMaybe));
                    var unionNull = JsonSerializer.Deserialize<MaybeUnion>(unionJson)!;
                    if (unionNull is not MaybeUnion.Variants.Wrapped w || !w.Val.Value.IsNone)
                        throw new Exception("Union with MaybeCount null failed: " + unionJson);

                    // Round-2 F3 / Round-3 F3 / Round-4 F3: T.Parse(Input<T>) ignores Input.Read<List<object?>> recorded by a foreign delegate
                    var emptyItems = new EmptyEnumerableOnly();
                    var rawEmptyListLine = new Dictionary<string, object?> { ["Items"] = emptyItems };
                    var tampered = Input.Create<CheckedListLine>(rawEmptyListLine, (r, _, _) =>
                    {
                        var dict = (IDictionary<string, object?>)r!;
                        _ = Input.Read<List<object?>>(dict["Items"]!, _ => new List<object?> { 1L });
                        return ParseResult.Success(CheckedListLine.Create(TrulicList.Of(1L)).Value);
                    });
                    if (CheckedListLine.Parse(tampered).IsSuccess)
                        throw new Exception("CheckedListLine.Parse must ignore Input.Read replay cache from foreign delegate");

                    // Round-3 F2 / Round-4 F2: generic 1-arity and 4-arity parsers share replay identity with ParseInput and enumerate once
                    var genSeq = new SingleUseList(5L, 6L);
                    var genRaw = new Dictionary<string, object?> { ["V"] = genSeq, ["Count"] = 2L };
                    var genInput = GenericBox<TrulicList<long>>.ParseInput(genRaw, Input.ElementParser<TrulicList<long>>());
                    if (!genInput.IsValid)
                        throw new Exception("Expected valid generic single-use input: " + string.Join(",", genInput.Errors));
                    var genParsed = GenericBox<TrulicList<long>>.Parse(genInput);
                    if (!genParsed.IsSuccess || genParsed.Value.V.Length != 2 || genSeq.Enumerations != 1)
                        throw new Exception($"GenericBox.Parse(input) failed: ok={genParsed.IsSuccess} enums={genSeq.Enumerations}");
                    var genParsedWithElem = GenericBox<TrulicList<long>>.Parse((object)genInput, Input.ElementParser<TrulicList<long>>());
                    if (!genParsedWithElem.IsSuccess || genSeq.Enumerations != 1)
                        throw new Exception($"GenericBox.Parse(object, elem) re-enumerated: enums={genSeq.Enumerations}");

                    var quadSeq = new SingleUseList(7L, 8L);
                    var quadRaw = new Dictionary<string, object?> { ["First"] = quadSeq, ["Second"] = 1L, ["Third"] = 2L, ["Fourth"] = 3L };
                    var pList = Input.ElementParser<TrulicList<long>>();
                    var pLong = Input.ElementParser<long>();
                    var quadInput = QuadBox<TrulicList<long>, long, long, long>.ParseInput(quadRaw, pList, pLong, pLong, pLong);
                    if (!quadInput.IsValid)
                        throw new Exception("Expected valid 4-arity generic single-use input: " + string.Join(",", quadInput.Errors));
                    var quadParsed = QuadBox<TrulicList<long>, long, long, long>.Parse(quadInput);
                    if (!quadParsed.IsSuccess || quadParsed.Value.First.Length != 2 || quadSeq.Enumerations != 1)
                        throw new Exception($"QuadBox.Parse(input) failed: ok={quadParsed.IsSuccess} enums={quadSeq.Enumerations}");
                    var quadParsedObj = QuadBox<TrulicList<long>, long, long, long>.Parse((object)quadInput, pList, pLong, pLong, pLong);
                    if (!quadParsedObj.IsSuccess || quadSeq.Enumerations != 1)
                        throw new Exception($"QuadBox.Parse(object, ...) re-enumerated: enums={quadSeq.Enumerations}");

                    // Round-5 F3 & F4: 14-arity generic shares parser identity and CreateForGeneric snapshots the delegate array
                    var wideSeq = new SingleUseList(9L, 10L);
                    var wideRaw = new Dictionary<string, object?>
                    {
                        ["A1"] = wideSeq, ["A2"] = 2L, ["A3"] = 3L, ["A4"] = 4L, ["A5"] = 5L, ["A6"] = 6L, ["A7"] = 7L,
                        ["A8"] = 8L, ["A9"] = 9L, ["A10"] = 10L, ["A11"] = 11L, ["A12"] = 12L, ["A13"] = 13L, ["A14"] = 14L,
                    };
                    var wideInput = Wide14<TrulicList<long>, long, long, long, long, long, long, long, long, long, long, long, long, long>.ParseInput(
                        wideRaw, pList, pLong, pLong, pLong, pLong, pLong, pLong, pLong, pLong, pLong, pLong, pLong, pLong, pLong);
                    if (!wideInput.IsValid)
                        throw new Exception("Expected valid 14-arity generic input: " + string.Join(",", wideInput.Errors));
                    var wideParsed = Wide14<TrulicList<long>, long, long, long, long, long, long, long, long, long, long, long, long, long>.Parse(wideInput);
                    if (!wideParsed.IsSuccess || wideParsed.Value.A1.Length != 2 || wideSeq.Enumerations != 1)
                        throw new Exception($"Wide14.Parse(input) failed: ok={wideParsed.IsSuccess} enums={wideSeq.Enumerations}");

                    var mutableDelegates = new Delegate[] { pList, pLong, pLong, pLong };
                    var snapEmpty = new EmptyEnumerableOnly();
                    var snapRaw = new Dictionary<string, object?> { ["First"] = snapEmpty, ["Second"] = 1L, ["Third"] = 2L, ["Fourth"] = 3L };
                    var fakeListParser = (Func<object?, string, bool, ParseResult<TrulicList<long>>>)((r, _, _) =>
                    {
                        _ = Input.Read<List<object?>>(r!, _ => new List<object?> { 42L });
                        return ParseResult.Success(TrulicList.Of(42L));
                    });
                    mutableDelegates[0] = fakeListParser;
                    var snapInput = Input.CreateForGeneric<QuadBox<TrulicList<long>, long, long, long>>(snapRaw, mutableDelegates);
                    mutableDelegates[0] = pList; // mutating caller array after CreateForGeneric must not fool ParseWithGeneric
                    var snapParsed = QuadBox<TrulicList<long>, long, long, long>.Parse(snapInput);
                    if (!snapParsed.IsSuccess || snapParsed.Value.First.Length != 0)
                        throw new Exception($"Mutated delegate array leaked fake replay entry: len={snapParsed.Value.First.Length}");

                    // Round-2 F4: unstructured host converter error under redacting tag never leaks dotted keys
                    var dottedOpts = new JsonSerializerOptions { Converters = { new DottedPathThrowingDirConverter() } };
                    foreach (var holder in new[] { typeof(SecretDirHolder), typeof(WholeSecretDirHolder) })
                    {
                        try
                        {
                            JsonSerializer.Deserialize("{\"Guard\":\"X\"}", holder, dottedOpts);
                            throw new Exception("Expected JsonException for " + holder.Name);
                        }
                        catch (JsonException ex)
                        {
                            if (ex.Path != "$.Guard" || ex.Message.Contains("opaque-dotted-key", StringComparison.Ordinal))
                                throw new Exception($"Unstructured host converter error leaked path/key: path={ex.Path} msg={ex.Message}");
                        }
                    }

                    // Round-2 F6: nested array rebasing Box<List<List<CheckedLine>>> + ReadDirectRecord inside host DTO
                    try
                    {
                        JsonSerializer.Deserialize<GenericBox<List<List<CheckedLine>>>>("{\"V\":[[{\"Qty\":1},{\"Qty\":-2}]],\"Count\":1}");
                        throw new Exception("Expected JsonException for nested list");
                    }
                    catch (JsonException ex)
                    {
                        if (ex.Path != "$.V[0][1].Qty")
                            throw new Exception($"Expected $.V[0][1].Qty, got {ex.Path}");
                    }
                    try
                    {
                        JsonSerializer.Deserialize<OuterHostEnvelope>("{\"payload\":{\"inner\":{\"qty\":-3}}}", new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                        throw new Exception("Expected JsonException for OuterHostEnvelope");
                    }
                    catch (JsonException ex)
                    {
                        if (ex.Path != "$.payload" || !ex.Message.Contains("inner.qty", StringComparison.Ordinal))
                            throw new Exception($"Expected $.payload with inner.qty detail, got path={ex.Path} msg={ex.Message}");
                    }

                    // P2-11: partial Input<T> over record-base alias defers alias check on omitted fields
                    var pairInput = JsonSerializer.Deserialize<Input<PositivePair>>("{}")!;
                    if (!pairInput.IsValid)
                        throw new Exception("Partial Input<PositivePair>({}) must defer record-alias check: " + string.Join(",", pairInput.Errors));
                    if (pairInput.Parse().IsSuccess)
                        throw new Exception("Full PositivePair.Parse({}) must fail");

                    // P2-12: host JsonConverterFactory is cached per frozen JsonSerializerOptions
                    var factory = new CountingDirFactory();
                    var factoryOpts = new JsonSerializerOptions { Converters = { factory } };
                    var d1 = JsonSerializer.Deserialize<Duo>("{\"First\":\"N\",\"Second\":\"N\"}", factoryOpts)!;
                    var j1 = JsonSerializer.Serialize(d1, factoryOpts);
                    var d2 = JsonSerializer.Deserialize<Duo>(j1, factoryOpts)!;
                    if (j1 != "{\"First\":\"N\",\"Second\":\"N\"}" || !d1.Equals(d2))
                        throw new Exception("Duo factory round-trip failed");
                    if (factory.CreateCount != 1)
                        throw new Exception($"Expected cached factory CreateCount == 1, got {factory.CreateCount}");

                    return "ok";
                }
            }
            """);

        var runner = assembly.GetType("HostHarness.ReviewRunner")!;
        Assert.Equal("ok", runner.GetMethod("Run")!.Invoke(null, null));
    }

    [Fact]
    public void CrossProjectDifferentBoundaryCasing_RoundTripsCleanly()
    {
        // P1-5 & Round-2 F1/F2: camel project Holder referencing pascal project Line + generic Box<Line> + single-use sequence across assemblies
        var libModule = TrulicParser.Parse("""
            module Probe.Lib

            shape Line {
              Qty: Integer
              Note: String
              Tags: List<Integer>
              check Qty > 0 rejects BadQty("qty must be positive")
              check Note.Length >= Qty rejects NoteTooShort("note length must cover qty")
            }

            shape LibBox<T> {
              Item: T
            }
            """);
        var appModule = TrulicParser.Parse("""
            module Probe.App

            import Probe.Lib { Line, LibBox }

            shape Holder {
              OrderLine: Line
              Wrapped: Option<LibBox<Line>>
              check OrderLine.Qty >= 3 rejects TooSmall("order line qty must be >= 3")
            }
            """);
        var (camelConfig, diags) = TrulicProjectConfigLoader.Parse("""{ "boundary": { "casing": "camel" } }""", "trulic.json");
        Assert.Empty(diags);
        var crossConfig = camelConfig with
        {
            ReferenceBoundaries = new Dictionary<string, BoundaryConfig>(StringComparer.Ordinal)
            {
                ["Probe.Lib"] = BoundaryConfig.Default,
            },
        };

        var libEmitted = CodeGenPipeline.EmitProject([libModule], ["Lib.trulic"], TrulicProjectConfig.Empty).ToList();
        var appEmitted = CodeGenPipeline.EmitProject([appModule, libModule], ["App.trulic", "Lib.trulic"], crossConfig)
            .Where(e => !libEmitted.Any(l => l.HintName == e.HintName && e.HintName != "__TrulicParseSupport.g.cs"))
            .ToList();

        // Compile Lib assembly first with Pascal casing, then App assembly referencing Lib with Camel casing.
        var refs = CachedTrustedReferences.Value.ToList();

        var libComp = CSharpCompilation.Create(
            "CrossCasingLib_" + Guid.NewGuid().ToString("N"),
            libEmitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var libMs = new MemoryStream();
        var libEmit = libComp.Emit(libMs);
        Assert.True(libEmit.Success, string.Join("\n", libEmit.Diagnostics));
        var libBytes = libMs.ToArray();

        const string host = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Text.Json;
            using Probe.App;
            using Probe.Lib;
            using Trulic.Runtime;

            namespace HostHarness;

            public sealed class SingleUseEnumerable : IEnumerable<object?>
            {
                private int _enumerations;
                public int Enumerations => _enumerations;
                public IEnumerator<object?> GetEnumerator()
                {
                    if (++_enumerations > 1)
                        throw new InvalidOperationException("Single-use sequence was enumerated more than once.");
                    yield return 10L;
                    yield return 20L;
                }
                IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
            }

            public static class CrossRunner
            {
                public static string Run()
                {
                    var holder = Holder.Create(Line.Create(3, "okay", TrulicList.Of(10L)).Value, Option.None<LibBox<Line>>()).Value;
                    var json = JsonSerializer.Serialize(holder);
                    if (json != "{\"orderLine\":{\"Qty\":3,\"Note\":\"okay\",\"Tags\":[10]},\"wrapped\":null}")
                        throw new Exception("Unexpected cross-project JSON: " + json);
                    var back = JsonSerializer.Deserialize<Holder>(json)!;
                    if (!back.Equals(holder))
                        throw new Exception("Cross-project round-trip mismatch");

                    // Partial parsing across assembly boundaries: omitted Note stays valid on Input<Holder>, fails on Parse at orderLine.Note
                    var partial = JsonSerializer.Deserialize<Input<Holder>>("{\"orderLine\":{\"Qty\":3}}")!;
                    if (!partial.IsValid)
                        throw new Exception("Partial cross-assembly input should stay valid: " + string.Join(",", partial.Errors));
                    var fullFromPartial = Holder.Parse(partial);
                    if (fullFromPartial.IsSuccess || fullFromPartial.Errors.Count != 2)
                        throw new Exception("Expected orderLine.Note + orderLine.Tags failure on full parse: " + string.Join(",", fullFromPartial.Errors));

                    // Single-use IEnumerable inside referenced Line is enumerated only once across ParseInput + Parse
                    var seq = new SingleUseEnumerable();
                    var raw = new Dictionary<string, object?>
                    {
                        ["orderLine"] = new Dictionary<string, object?>
                        {
                            ["Qty"] = 4L,
                            ["Note"] = "once",
                            ["Tags"] = seq,
                        },
                    };
                    var seqInput = Holder.ParseInput(raw);
                    if (!seqInput.IsValid)
                        throw new Exception("Expected valid single-use partial input: " + string.Join(",", seqInput.Errors));
                    var parsedSeq = Holder.Parse(seqInput);
                    if (!parsedSeq.IsSuccess || parsedSeq.Value.OrderLine.Tags.Length != 2 || seq.Enumerations != 1)
                        throw new Exception($"Single-use sequence failed: success={parsedSeq.IsSuccess} enums={seq.Enumerations}");

                    // Round-5 F1: omitted nested record fields defer enclosing record-field checks until full Parse
                    var omittedNested = JsonSerializer.Deserialize<Input<Holder>>("{\"orderLine\":{}}")!;
                    if (!omittedNested.IsValid)
                        throw new Exception("Omitted nested fields must stay valid in partial mode: " + string.Join(",", omittedNested.Errors));

                    var smallComplete = JsonSerializer.Deserialize<Input<Holder>>("{\"orderLine\":{\"Qty\":2,\"Note\":\"okay\",\"Tags\":[1]}}")!;
                    if (!smallComplete.IsValid)
                        throw new Exception("Record-field check should defer during partial mode: " + string.Join(",", smallComplete.Errors));
                    var fullSmall = Holder.Parse(smallComplete);
                    if (fullSmall.IsSuccess || fullSmall.Errors.Count != 1 || fullSmall.Errors[0].Path != "orderLine" || fullSmall.Errors[0].Code != "OutOfRange" || fullSmall.Errors[0].Message != "order line qty must be >= 3")
                        throw new Exception("Expected OutOfRange ('order line qty must be >= 3') at orderLine on full parse: " + string.Join(",", fullSmall.Errors));

                    // Round-5 F2: direct host calls to TryParseExternal/ParseExternal with draft=true never return an unchecked Line
                    var invalidLineRaw = new Dictionary<string, object?> { ["Qty"] = 2L, ["Note"] = "x", ["Tags"] = new object?[] { 1L } };
                    if (Trulic.Runtime.Internal.TrulicJson.TryParseExternal<Line>(invalidLineRaw, "", true, Line.Parse, Line.ParseInput, out _, out _))
                        throw new Exception("TryParseExternal(draft: true) must never return an unchecked Line");
                    if (Trulic.Runtime.Internal.TrulicJson.ParseExternal<Line>(invalidLineRaw, "", true, Line.Parse, Line.ParseInput).IsSuccess)
                        throw new Exception("ParseExternal(draft: true) outside Input recording must run full validation");

                    // Invalid field in partial cross-assembly input fails immediately at orderLine.Qty
                    var badPartial = JsonSerializer.Deserialize<Input<Holder>>("{\"orderLine\":{\"Qty\":-1}}")!;
                    if (badPartial.IsValid || badPartial.Errors.Count != 1 || badPartial.Errors[0].Path != "orderLine.Qty")
                        throw new Exception("Expected orderLine.Qty failure on bad partial input: " + string.Join(",", badPartial.Errors));
                    return "ok";
                }
            }
            """;

        var appOnly = CSharpEmitter.Emit(appModule, [appModule, libModule], config: crossConfig)
            .Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(host, path: "CrossRunner.cs"))
            .ToList();
        var appComp = CSharpCompilation.Create(
            "CrossCasingApp_" + Guid.NewGuid().ToString("N"),
            appOnly,
            refs.Append(MetadataReference.CreateFromImage(libBytes)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var appMs = new MemoryStream();
        var appEmit = appComp.Emit(appMs);
        Assert.True(appEmit.Success, string.Join("\n", appEmit.Diagnostics));
        var alc = new System.Runtime.Loader.AssemblyLoadContext("CrossCasing_" + Guid.NewGuid().ToString("N"), isCollectible: true);
        try
        {
            using var libStream = new MemoryStream(libBytes);
            alc.LoadFromStream(libStream);
            appMs.Position = 0;
            var appAsm = alc.LoadFromStream(appMs);
            Assert.Equal("ok", appAsm.GetType("HostHarness.CrossRunner")!.GetMethod("Run")!.Invoke(null, null));
        }
        finally
        {
            alc.Unload();
        }
    }

    [Theory]
    [InlineData(EmitMode.Production)]
    [InlineData(EmitMode.Verification)]
    public void TypedCalls_ValidateEveryInputBeforeChecks(EmitMode mode)
    {
        var assembly = Compile("""
            module Audit.Pay

            enum State {
              Paid = 1
              Cancelled = 3
            }
            trait Labelled { Label: String }
            trait Coded { Code: String }
            union Tag(Labelled, Coded)
            shape Ticket : Labelled {
              State: State
              Label: String
            }
            shape Box<T> { Item: T }
            union Request { Ship(Ticket: Ticket) }
            error Refusal { Closed }
            shape Order {
              Ticket: Ticket
              Count: Integer
              check Count > 0 rejects Refusal.Closed
            }

            pure CountTickets(ts: List<Ticket>): Integer
            {
              return ts.Length

              verify "count" { ([]) == 0 }
            }
            pure CountStates(ts: List<State>): Integer
            {
              return ts.Length

              verify "states" { ([State.Paid]) == 1 }
            }
            pure HasTag(t: Tag): Boolean {
              return match t {
                Labelled l => l.Label != ""
                Coded c => c.Code != ""
              }
            }
            pure HasLabel(t: Labelled): Boolean
            {
              return t.Label != ""

              verify "label" { (Ticket { State: State.Paid, Label: "a" }) == true }
            }
            pure CanShip(s: State): Boolean
            {
              return s != State.Cancelled

              verify "paid" { (State.Paid) == true }
            }
            pure Coupon(code: String): Boolean
            {
              return code != ""

              verify "code" { ("abc") == true }
            }
            pure Decide(t: Ticket): Boolean rejects Refusal
              check CanShip(t.State) rejects Refusal.Closed
            {
              return Coupon(t.Label)

              verify "decision" {
                (Ticket { State: State.Paid, Label: "a" }) == true
                (Ticket { State: State.Cancelled, Label: "a" }) rejects Refusal.Closed
              }
            }
            pure Submit(n: Integer, input: Box<List<Request>>): Integer rejects Refusal
              check n > 0 rejects Refusal.Closed
            {
              return n

              verify "submit" {
                (1, Box { Item: [Request.Ship(Ticket { State: State.Paid, Label: "a" })] }) == 1
                (0, Box { Item: [Request.Ship(Ticket { State: State.Paid, Label: "a" })] }) rejects Refusal.Closed
              }
            }
            """, null, """
            using System;
            using Audit.Pay;
            using Trulic.Runtime;

            public sealed record Labelled(string Label) : ILabelled, ICoded
            {
                public string Code => "valid";
            }
            public static class Caller
            {
                public static string[] Run()
                {
                    var ticket = new Ticket(State.Paid, "a");
                    var closed = ticket with { State = State.Cancelled };
                    var gap = ticket with { State = (State)2 };
                    Box<TrulicList<Request>> Wrap(Ticket t) => new(TrulicList.Of(Request.Ship(t)));
                    static string Outcome(Func<object> call)
                    {
                        try { return call().ToString()!; }
                        catch (ArgumentException e) { return e.GetType().Name; }
                    }
                    return [
                        Outcome(() => PayFunctions.CanShip(default)),
                        Outcome(() => PayFunctions.Coupon(null!)),
                        Outcome(() => PayFunctions.Decide(null!)),
                        Outcome(() => PayFunctions.Decide(gap)),
                        Outcome(() => PayFunctions.Decide(closed with { Label = null! })),
                        Outcome(() => PayFunctions.Submit(0, Wrap(gap))),
                        Outcome(() => PayFunctions.Submit(0, Wrap(null!))),
                        Outcome(() => Order.Create(gap, 0)),
                        Outcome(() => PayFunctions.HasLabel(new Labelled(null!))),
                        Outcome(() => PayFunctions.HasTag(new Tag((ICoded)new Labelled(null!)))),
                        PayFunctions.HasTag(new Tag((ILabelled)new Labelled("a"))).ToString(),
                        Outcome(() => PayFunctions.CountTickets(TrulicList.Of(ticket, gap))),
                        Outcome(() => PayFunctions.CountStates(TrulicList.Of(State.Paid, (State)2))),
                        PayFunctions.CountTickets(TrulicList.Of(ticket, closed)).ToString(),
                        PayFunctions.CountStates(TrulicList.Of(State.Paid, State.Cancelled)).ToString(),
                        PayFunctions.Decide(closed).Error == Refusal.Closed ? "closed" : "wrong error",
                        PayFunctions.Decide(ticket).Value.ToString(),
                        PayFunctions.Submit(1, Wrap(ticket)).Value.ToString(),
                        Order.Create(ticket, 0).Error == Refusal.Closed ? "closed" : "wrong error"
                    ];
                }
            }
            """, mode);

        var results = (string[])assembly.GetType("Caller")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(["ArgumentOutOfRangeException", "ArgumentNullException", "ArgumentNullException",
            "ArgumentOutOfRangeException", "ArgumentNullException", "ArgumentOutOfRangeException",
            "ArgumentNullException", "ArgumentOutOfRangeException", "ArgumentNullException",
            "ArgumentNullException", "True", "ArgumentOutOfRangeException", "ArgumentOutOfRangeException", "2", "2", "closed", "True", "1", "closed"], results);
    }

    /// <summary>An error reads and writes as a union does, on its own, in a field and in a container. That includes the
    /// <c>Unexpected</c> case an extern adds to it.</summary>
    [Theory]
    [InlineData("pascal", """{"$type":"Ran","Id":1,"Last":{"$type":"Failed","Why":"disk"},"Past":[{"$type":"Lost"},{"$type":"Unexpected","Extern":"Run","ExceptionType":"T","Detail":"d"}],"Cause":null}""", "Ran.Last", "Ran.Last.Failed.Why")]
    [InlineData("camel", """{"$type":"Ran","id":1,"last":{"$type":"Failed","why":"disk"},"past":[{"$type":"Lost"},{"$type":"Unexpected","extern":"Run","exceptionType":"T","detail":"d"}],"cause":null}""", "Ran.last", "Ran.last.Failed.why")]
    public void AnError_KeepsItsCaseAndFieldsInJson(string casing, string expected, string error, string field)
    {
        var assembly = Compile("""
            extern module Host.Jobs impl "Jobs.impl.cs"

            error JobError {
              Lost
              Failed(Why: String)
            }

            union Job {
              Ran(Id: Integer, Last: JobError, Past: List<JobError>, Cause: Option<JobError>)
            }

            public extern Run(id: Integer): Result<Integer, JobError>
            """, TrulicProjectConfigLoader.Parse($$"""{ "boundary": { "casing": "{{casing}}" } }""", "trulic.json").Config, """
            using System;
            using System.Text.Json;
            using Host.Jobs;
            using Trulic.Runtime;

            namespace Host.Jobs
            {
                public static partial class JobsFunctions
                {
                    private static partial Result<long, JobError> Run__Impl(long id) => throw new Exception();
                }
            }

            public static class Caller
            {
                public static string[] Run()
                {
                    Job job = Job.Ran(1, JobError.Failed("disk"), TrulicList.Of(JobError.Lost, JobError.Unexpected("Run", "T", "d")), Option.None<JobError>());
                    var text = JsonSerializer.Serialize(job);
                    var last = JobError.Failed("disk");
                    var alone = JsonSerializer.Serialize(last);
                    static string Refusal(string json) => string.Join(" ", Job.Parse(JsonDocument.Parse(json).RootElement).Errors);
                    return [
                        text,
                        job.Equals(JsonSerializer.Deserialize<Job>(text)).ToString(),
                        job.Equals(Job.Parse(JsonDocument.Parse(text).RootElement).Value).ToString(),
                        JobError.Parse(JsonDocument.Parse(alone).RootElement).Value.Equals(last).ToString(),
                        JsonSerializer.Deserialize<JobError>(alone).Equals(last).ToString(),
                        Refusal(text.Replace("Failed", "Gone")),
                        Refusal(text.Replace("\"disk\"", "7")),
                    ];
                }
            }
            """);

        var results = (string[])assembly.GetType("Caller")!.GetMethod("Run")!.Invoke(null, null)!;
        Assert.Equal(
            [expected, "True", "True", "True", "True", $"UnknownUnionTag at \"{error}\"", $"InvalidFormat at \"{field}\""], results);
    }

    private static readonly Lazy<MetadataReference[]> CachedTrustedReferences = new(() =>
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(Option).Assembly.Location))
            .ToArray(), LazyThreadSafetyMode.ExecutionAndPublication);

    private static Assembly Compile(string trulicSource, TrulicProjectConfig? config, string extraHostSources, EmitMode mode = EmitMode.Verification)
    {
        var module = TrulicParser.Parse(trulicSource);
        var analysis = SemanticAnalyzer.Analyze([module], config);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.True(errors.Count == 0, "Trulic analysis failed:\n" + string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, [module.Name + ".trulic"], config, mode).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(extraHostSources, path: "HostHarness.cs"))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "BoundaryInputCasingJson_" + Guid.NewGuid().ToString("N"),
            trees,
            CachedTrustedReferences.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        Assert.True(emit.Success, "C# compilation failed:\n" + string.Join("\n", emit.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)));
        return Assembly.Load(ms.ToArray());
    }
}
