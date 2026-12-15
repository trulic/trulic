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

        tag Secret propagates blocks [Logging]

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

    private static Assembly Compile(string trulicSource, TrulicProjectConfig? config, string extraHostSources)
    {
        var module = TrulicParser.Parse(trulicSource);
        var analysis = SemanticAnalyzer.Analyze([module], config);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .ToList();
        Assert.True(errors.Count == 0, "Trulic analysis failed:\n" + string.Join("\n", errors.Select(e => $"{e.Code}: {e.Message}")));

        var emitted = CodeGenPipeline.EmitProject(analysis.Modules, [module.Name + ".trulic"], config).ToList();
        var trees = emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName))
            .Append(CSharpSyntaxTree.ParseText(extraHostSources, path: "HostHarness.cs"))
            .ToList();

        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .Cast<MetadataReference>()
            .Append(MetadataReference.CreateFromFile(typeof(Option).Assembly.Location))
            .ToList();

        var compilation = CSharpCompilation.Create(
            "BoundaryInputCasingJson_" + Guid.NewGuid().ToString("N"),
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        Assert.True(emit.Success, "C# compilation failed:\n" + string.Join("\n", emit.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)));
        return Assembly.Load(ms.ToArray());
    }
}
