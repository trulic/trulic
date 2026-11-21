using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The host's <c>JsonSerializer</c> reads a time value by the text rule of
/// <c>Parse</c>, at every position a generated type holds one. Before, a
/// shape's or an entity's field, and a type argument of a generic
/// declaration, were read by the host's own converter: an <c>Instant</c>
/// without an offset took the machine's offset, and a <c>Duration</c> in ISO
/// 8601 (<c>PT2M</c>) was refused.
/// <para>
/// The grid crosses the TYPE (each time scalar), the POSITION (a shape field,
/// an entity field, an <c>Option</c>, a <c>List</c>, a <c>Map</c> value, an
/// alias, the type argument of a generic shape, a type case and an inline
/// case's field) and the TEXT. Its
/// expected side is <c>Parse</c> on the same text at a plain shape field, so
/// a cell holds when the host read gives the value <c>Parse</c> gives, or
/// refuses where <c>Parse</c> refuses. A few cells are pinned to constants as
/// well (<see cref="Pinned"/>), so the two sides cannot agree on a wrong
/// value. The machine zone is the CI <c>timezone</c> job's axis: it runs this
/// suite under three zones, and every expected value here is zone-free.
/// </para>
/// </summary>
public class TimeTextJsonBoundaryGridTests
{
    /// <summary>Each time scalar with the host type it emits as.</summary>
    internal static readonly (string Name, Type Host)[] Types =
    [
        ("Instant", typeof(DateTimeOffset)),
        ("LocalDateTime", typeof(System.DateTime)),
        ("Duration", typeof(TimeSpan)),
        ("Date", typeof(DateOnly)),
        ("Time", typeof(TimeOnly)),
    ];

    internal static readonly string[] Positions = ["shape", "entity", "option", "list", "map", "alias", "generic", "typeCase", "inlineCase"];

    /// <summary>A text with an offset, without one, an ISO and a .NET
    /// duration, a bare date, a bare time, a culture date, and no date.</summary>
    internal static readonly string[] Texts =
    [
        "2026-01-01T10:00:00Z",
        "2026-01-01T10:00:00+02:00",
        "2026-01-01T10:00:00",
        "PT2M",
        "00:02:00",
        "2026-01-20",
        "09:30:00",
        "01/20/2026",
        "not a time",
    ];

    public static IEnumerable<object[]> Cells() =>
        from type in Types
        from position in Positions
        from text in Texts
        select new object[] { type.Name, position, text };

    [Fact]
    public void TheGrid_HasEveryCell() =>
        Assert.Equal(Types.Length * Positions.Length * Texts.Length, Cells().Count());

    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryCell_ReadsAsParseReads(string type, string position, string text)
    {
        var assembly = Assembly.Value;
        var expected = ParseOutcome(assembly, type, text);
        var actual = JsonOutcome(assembly, type, position, text);
        Assert.Equal(expected, actual);
    }

    /// <summary>The cells the grid's two sides could otherwise agree on
    /// wrongly: an offset-less <c>Instant</c> is refused, an offset is read
    /// from the text, an ISO <c>Duration</c> is read, and a
    /// <c>LocalDateTime</c> with an offset is refused.</summary>
    public static TheoryData<string, string, string?> Pinned() => new()
    {
        { "Instant", "2026-01-01T10:00:00", null },
        { "Instant", "2026-01-01T10:00:00+02:00", "2026-01-01T08:00:00.0000000+00:00" },
        { "Duration", "PT2M", "00:02:00" },
        { "Duration", "00:02:00", "00:02:00" },
        { "LocalDateTime", "2026-01-01T10:00:00", "2026-01-01T10:00:00.0000000" },
        { "LocalDateTime", "2026-01-01T10:00:00Z", null },
    };

    [Theory]
    [MemberData(nameof(Pinned))]
    public void APinnedCell_HasItsValueAtEveryPosition(string type, string text, string? value)
    {
        var assembly = Assembly.Value;
        Assert.Equal(value, ParseOutcome(assembly, type, text));
        foreach (var position in Positions)
            Assert.Equal(value, JsonOutcome(assembly, type, position, text));
    }

    /// <summary>A value <c>JsonSerializer</c> writes reads back, through
    /// <c>Parse</c> and <c>JsonSerializer</c>, as the same value.</summary>
    [Theory]
    [InlineData("Instant", "2026-01-01T10:00:00+02:00")]
    [InlineData("LocalDateTime", "2026-01-01T10:00:00")]
    [InlineData("Duration", "PT2M")]
    [InlineData("Date", "2026-01-20")]
    [InlineData("Time", "09:30:00")]
    public void AWrittenValue_ReadsBackThroughBothPaths(string type, string text)
    {
        var assembly = Assembly.Value;
        foreach (var position in Positions)
        {
            var (host, json) = Input(assembly, type, position, text);
            var value = JsonSerializer.Deserialize(json, host)!;
            var written = JsonSerializer.Serialize(value, host);
            Assert.Equal(value, JsonSerializer.Deserialize(written, host));
            if (position == "shape")
                Assert.Equal(ParseOutcome(assembly, type, text), ParseOutcome(assembly, type, written, wrapped: true));
        }
    }

    /// <summary>
    /// A field that carries an instant declares its own property, and the
    /// property carries the field's attributes: its JSON converter and its
    /// tags. On the positional parameter the compiler dropped both, so the
    /// host read the field by its own rule and a host reflecting over the
    /// property found no tag.
    /// </summary>
    [Fact]
    public void AnInstantFieldsProperty_CarriesItsTagAndItsConverter()
    {
        var assembly = Compile("""
            module Test.Tagged

            tag PII

            shape Signed {
              @PII
              At: Instant
              @PII
              By: String
            }

            entity Visit {
              Id: Uuid
              @PII
              At: Instant
            }
            """);
        foreach (var (name, json) in new[]
                 {
                     ("Signed", """{"At":"2026-01-01T10:00:00+02:00","By":"x"}"""),
                     ("Visit", """{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","At":"2026-01-01T10:00:00+02:00"}"""),
                 })
        {
            var type = assembly.GetType($"Test.Tagged.{name}", throwOnError: true)!;
            var value = JsonSerializer.Deserialize(json, type)!;
            Assert.True(Trulic.Runtime.TrulicTags.Has(value, "At", "PII"), $"{name}.At carries no PII tag");
            Assert.NotNull(type.GetProperty("At")!.GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json.Replace("+02:00", "", StringComparison.Ordinal), type));
        }
        Assert.True(Trulic.Runtime.TrulicTags.Has(
            JsonSerializer.Deserialize("""{"At":"2026-01-01T10:00:00Z","By":"x"}""", assembly.GetType("Test.Tagged.Signed")!)!, "By", "PII"));
    }

    private static readonly Lazy<Assembly> Assembly = new(() => Compile(Module()));

    private static string Module()
    {
        var sb = new System.Text.StringBuilder("""
            module Test.TimeText

            shape Pair<T> {
              V: T
            }

            """);
        foreach (var (name, _) in Types)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $$"""

                shape On{{name}} {
                  V: {{name}}
                }

                entity Held{{name}} {
                  Id: Uuid
                  V: {{name}}
                }

                shape Maybe{{name}} {
                  V: Option<{{name}}>
                }

                shape Many{{name}} {
                  V: List<{{name}}>
                }

                shape Keyed{{name}} {
                  V: Map<String, {{name}}>
                }

                type Stamp{{name}}: {{name}}

                shape Aliased{{name}} {
                  V: Stamp{{name}}
                }

                union Case{{name}}({{name}}, Boolean) {
                  At(V: {{name}})
                }
                """);
        }
        return sb.ToString();
    }

    /// <summary><c>Parse</c> of <paramref name="text"/> at a plain shape
    /// field: the value's round-trip text, or null when it is refused.</summary>
    private static string? ParseOutcome(Assembly assembly, string type, string text, bool wrapped = false)
    {
        var shape = assembly.GetType($"Test.TimeText.On{type}", throwOnError: true)!;
        var json = wrapped ? text : $$"""{"V":{{JsonSerializer.Serialize(text)}}}""";
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(json)!;
        var result = shape.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [input])!;
        if (!(bool)result.GetType().GetProperty("IsSuccess")!.GetValue(result)!)
            return null;
        return Render(shape.GetProperty("V")!.GetValue(result.GetType().GetProperty("Value")!.GetValue(result)));
    }

    /// <summary><c>JsonSerializer</c>'s read of <paramref name="text"/> at
    /// <paramref name="position"/>: the value's round-trip text, or null
    /// when it is refused.</summary>
    private static string? JsonOutcome(Assembly assembly, string type, string position, string text)
    {
        var (host, json) = Input(assembly, type, position, text);
        object? value;
        try
        {
            value = JsonSerializer.Deserialize(json, host);
        }
        catch (JsonException)
        {
            return null;
        }
        return Render(Field(value!, position));
    }

    private static (Type Host, string Json) Input(Assembly assembly, string type, string position, string text)
    {
        var quoted = JsonSerializer.Serialize(text);
        var hostType = Types.Single(t => t.Name == type).Host;
        Type Named(string name) => assembly.GetType($"Test.TimeText.{name}", throwOnError: true)!;
        return position switch
        {
            "shape" => (Named("On" + type), $$"""{"V":{{quoted}}}"""),
            "entity" => (Named("Held" + type), $$"""{"Id":"0f8fad5b-d9cb-469f-a165-70867728950e","V":{{quoted}}}"""),
            "option" => (Named("Maybe" + type), $$"""{"V":{{quoted}}}"""),
            "list" => (Named("Many" + type), $$"""{"V":[{{quoted}}]}"""),
            "map" => (Named("Keyed" + type), $$$"""{"V":{"k":{{{quoted}}}}}"""),
            "alias" => (Named("Aliased" + type), $$"""{"V":{{quoted}}}"""),
            "generic" => (assembly.GetType("Test.TimeText.Pair`1", throwOnError: true)!.MakeGenericType(hostType), $$"""{"V":{{quoted}}}"""),
            "typeCase" => (Named("Case" + type), $$"""{"case":"{{type}}","value":{{quoted}}}"""),
            "inlineCase" => (Named("Case" + type), $$$"""{"case":"At","value":{"V":{{{quoted}}}}}"""),
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };
    }

    /// <summary>The time value a read of <paramref name="position"/> holds.</summary>
    private static object? Field(object value, string position)
    {
        object? Get(object holder, string name) => holder.GetType().GetProperty(name)!.GetValue(holder);
        return position switch
        {
            "option" => Get(Get(value, "V")!, "Value"),
            "list" => ((System.Collections.IEnumerable)Get(value, "V")!).Cast<object>().Single(),
            "map" => Get(((System.Collections.IEnumerable)Get(value, "V")!).Cast<object>().Single(), "Value"),
            "alias" => Get(Get(value, "V")!, "Value"),
            "typeCase" => Get(value, "Value"),
            "inlineCase" => Get(Get(value, "Value")!, "V"),
            _ => Get(value, "V"),
        };
    }

    /// <summary>A value's round-trip text, its offset or kind included.</summary>
    private static string? Render(object? value) => value switch
    {
        DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
        System.DateTime local => local.Kind == DateTimeKind.Unspecified
            ? local.ToString("O", CultureInfo.InvariantCulture)
            : $"{local.ToString("O", CultureInfo.InvariantCulture)} ({local.Kind})",
        TimeSpan span => span.ToString("c", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("O", CultureInfo.InvariantCulture),
        TimeOnly time => time.ToString("O", CultureInfo.InvariantCulture),
        null => "<null>",
        _ => $"<{value.GetType().Name}>",
    };

    private static Assembly Compile(string source)
    {
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var errors = analysis.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Code != DiagnosticCodes.MissingHappyPathVerification)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        Assert.True(errors.Count == 0, "Analysis rejected the fixture:\n" + string.Join("\n", errors));
        var emitted = CodeGenPipeline
            .EmitProject(analysis.Modules, [.. analysis.Modules.Select(m => m.Name + ".trulic")], config: null)
            .ToList();
        var compilation = CSharpCompilation.Create(
            "TimeText_" + Guid.NewGuid().ToString("N"),
            emitted.Select(e => CSharpSyntaxTree.ParseText(e.SourceText, path: e.HintName)),
            RoslynReferences.Shared,
            new CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        using var peStream = new MemoryStream();
        RoslynCompilationAssert.EmitOrFail(compilation, peStream, emitted, "The fixture did not compile");
        return System.Reflection.Assembly.Load(peStream.ToArray());
    }
}
